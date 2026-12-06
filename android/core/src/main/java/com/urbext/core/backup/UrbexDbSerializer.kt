package com.urbext.core.backup

import com.urbext.domain.model.UrbexDbBundle
import com.urbext.domain.model.UrbexDbCounts
import com.urbext.domain.model.UrbexDbManifest
import com.urbext.domain.model.UrbexDbPayload
import com.urbext.domain.model.ZonePattern
import com.urbext.domain.model.normalizeBuildingState
import com.urbext.domain.model.normalizeObjectCategory
import com.urbext.domain.model.normalizeObjectIcon
import com.urbext.domain.model.normalizeObjectSubtype
import com.urbext.domain.model.normalizeZoneColor
import com.urbext.domain.model.normalizeZonePattern
import com.urbext.domain.model.normalizeZoneStyle
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import java.util.Locale

data class SchemaFieldDoc(
    val name: String,
    val type: String,
    val desc: String
)

data class SchemaSectionDoc(
    val section: String,
    val fields: List<SchemaFieldDoc>
)

sealed interface ParseUrbexDbResult {
    data class Valid(
        val bundle: UrbexDbBundle,
        val warnings: List<String> = emptyList()
    ) : ParseUrbexDbResult

    data class Invalid(val error: String) : ParseUrbexDbResult
}

object UrbexDbSerializer {
    const val FORMAT_ID = "urbex-t-db"
    const val SCHEMA_VERSION = "1.0.0"

    private val json = Json {
        prettyPrint = true
        ignoreUnknownKeys = true
        encodeDefaults = true
    }

    private val canonicalJson = Json {
        prettyPrint = false
        ignoreUnknownKeys = true
        encodeDefaults = true
    }

    private val ENUM_UPPER_KEYS = setOf(
        "category",
        "icon",
        "status",
        "buildingState",
        "securityLevel",
        "entryDifficulty",
        "section",
        "type",
        "kind",
        "role",
        "powerProfile",
        "coordinateFormat",
        "mapLayer",
        "defaultObjectsView",
        "pdaOrientation",
        "zoneStyle",
        "zonePattern",
        "mode",
        "toneMode",
        "powerLevel",
        "encryptionType"
    )

    private val ENUM_LOWER_KEYS = setOf(
        "provider",
        "conflictStrategy",
        "lastSyncStatus"
    )

    private fun hashCanonicalFnv1aDjb2(canonical: String): String {
        var h1 = 0x811c9dc5.toInt()
        var h2 = 5381
        for (ch in canonical) {
            val code = ch.code
            h1 = h1 xor code
            h1 *= 0x01000193
            h2 = (h2 * 33) xor code
        }
        val part1 = (h1.toLong() and 0xFFFFFFFFL).toString(16).padStart(8, '0')
        val part2 = (h2.toLong() and 0xFFFFFFFFL).toString(16).padStart(8, '0')
        return "uxdb-$part1$part2"
    }

    /**
     * Deterministic FNV-1a + DJB2 dual 32-bit checksum matching the Web PDA format.
     */
    fun computeChecksum(payload: UrbexDbPayload): String {
        val canonical = canonicalJson.encodeToString(payload)
        return hashCanonicalFnv1aDjb2(canonical)
    }

    private fun computeRawJsonChecksum(payloadObj: JsonObject): String {
        val canonical = canonicalJson.encodeToString(JsonObject.serializer(), payloadObj)
        return hashCanonicalFnv1aDjb2(canonical)
    }

    fun serialize(
        payload: UrbexDbPayload,
        deviceNodeId: String,
        exportedAt: Long = System.currentTimeMillis()
    ): String {
        val safePayload = CloudSyncCrypto.sanitizePayloadForSync(payload)
        val bundle = UrbexDbBundle(
            manifest = UrbexDbManifest(
                format = FORMAT_ID,
                version = SCHEMA_VERSION,
                exportedAt = exportedAt,
                deviceNodeId = deviceNodeId,
                checksum = computeChecksum(safePayload),
                counts = UrbexDbCounts(
                    objects = safePayload.objects.size,
                    meshMessages = safePayload.meshMessages.size,
                    baseArticles = safePayload.baseArticles.size,
                    archiveItems = safePayload.archiveItems.size
                )
            ),
            payload = safePayload
        )
        return json.encodeToString(bundle)
    }

    /**
     * Removes // line comments and block comments outside JSON string literals,
     * allowing hand-authored .urbexdb templates with inline documentation to parse cleanly.
     */
    fun stripJsonComments(raw: String): String {
        val input = if (raw.startsWith("\uFEFF")) raw.substring(1) else raw
        val out = StringBuilder(input.length)
        var inString = false
        var escaped = false
        var i = 0

        while (i < input.length) {
            val ch = input[i]
            val next = if (i + 1 < input.length) input[i + 1] else '\u0000'

            if (inString) {
                out.append(ch)
                if (escaped) {
                    escaped = false
                } else if (ch == '\\') {
                    escaped = true
                } else if (ch == '"') {
                    inString = false
                }
                i++
                continue
            }

            if (ch == '"') {
                inString = true
                out.append(ch)
                i++
                continue
            }

            if (ch == '/' && next == '/') {
                i += 2
                while (i < input.length && input[i] != '\n' && input[i] != '\r') {
                    i++
                }
                continue
            }

            if (ch == '/' && next == '*') {
                i += 2
                while (i < input.length) {
                    if (input[i] == '*' && i + 1 < input.length && input[i + 1] == '/') {
                        i += 2
                        break
                    }
                    if (input[i] == '\n') out.append('\n')
                    i++
                }
                continue
            }

            out.append(ch)
            i++
        }

        return out.toString()
    }

    fun parseAndVerify(raw: String): ParseUrbexDbResult {
        val cleaned = stripJsonComments(raw)
        val root = try {
            json.parseToJsonElement(cleaned).jsonObject
        } catch (_: Exception) {
            return ParseUrbexDbResult.Invalid("Файл повреждён или не является корректным JSON-контейнером .urbexdb.")
        }

        val manifestObj = root["manifest"] as? JsonObject
        val payloadObj = root["payload"] as? JsonObject
        if (manifestObj == null || payloadObj == null) {
            return ParseUrbexDbResult.Invalid("Некорректная структура контейнера .urbexdb (отсутствует manifest или payload).")
        }

        val format = manifestObj["format"]?.jsonPrimitive?.contentOrNull.orEmpty()
        if (format != FORMAT_ID) {
            return ParseUrbexDbResult.Invalid("Неизвестный формат контейнера: $format.")
        }

        val version = manifestObj["version"]?.jsonPrimitive?.contentOrNull?.trim()?.ifEmpty { "1.0.0" } ?: "1.0.0"
        val major = version.substringBefore('.')
        if (major != "1" && major != "2") {
            return ParseUrbexDbResult.Invalid("Неподдерживаемая версия формата: $version.")
        }

        val rawObjectsElem = payloadObj["objects"]
        if (rawObjectsElem !is JsonArray) {
            return ParseUrbexDbResult.Invalid("В контейнере .urbexdb отсутствует массив payload.objects.")
        }

        val rawChecksum = manifestObj["checksum"]?.jsonPrimitive?.contentOrNull?.trim().orEmpty()
        val isManualChecksum =
            rawChecksum.isEmpty() ||
                rawChecksum.equals("manual", ignoreCase = true) ||
                rawChecksum.equals("auto", ignoreCase = true)
        val rawJsonChecksum = computeRawJsonChecksum(payloadObj)
        val matchesRawChecksum = !isManualChecksum && rawChecksum == rawJsonChecksum

        val strictBundle = runCatching { json.decodeFromString<UrbexDbBundle>(cleaned) }.getOrNull()
        val matchesStrictChecksum = strictBundle != null && !isManualChecksum && rawChecksum == computeChecksum(strictBundle.payload)

        if (strictBundle != null && (matchesRawChecksum || matchesStrictChecksum)) {
            val fixedCounts = UrbexDbCounts(
                objects = strictBundle.payload.objects.size,
                meshMessages = strictBundle.payload.meshMessages.size,
                baseArticles = strictBundle.payload.baseArticles.size,
                archiveItems = strictBundle.payload.archiveItems.size
            )
            return ParseUrbexDbResult.Valid(
                bundle = strictBundle.copy(manifest = strictBundle.manifest.copy(counts = fixedCounts)),
                warnings = emptyList()
            )
        }

        // Normalize older-version, cross-version, Web-formatted, or manual .urbexdb JSON safely
        val warnings = mutableListOf<String>()
        if (isManualChecksum) {
            warnings.add("Импорт ручного шаблона .urbexdb (контрольная сумма пересчитана автоматически).")
        } else if (!matchesRawChecksum && !matchesStrictChecksum) {
            warnings.add("Файл импортирован из другой версии или изменён — схема нормализована и контрольная сумма пересчитана автоматически.")
        }

        val now = System.currentTimeMillis()
        val normalizedManifestJson = normalizeManifestJson(manifestObj)
        val normalizedPayloadJson = normalizePayloadJson(payloadObj, now)
        val normalizedRoot = buildJsonObject {
            put("manifest", normalizedManifestJson)
            put("payload", normalizedPayloadJson)
        }

        val decodedBundle = try {
            json.decodeFromJsonElement(UrbexDbBundle.serializer(), normalizedRoot)
        } catch (err: Exception) {
            return ParseUrbexDbResult.Invalid(
                "Ошибка чтения полей .urbexdb: ${err.message ?: "проверьте обязательные поля объектов"}."
            )
        }

        val preservedOrRecomputedChecksum =
            if (matchesRawChecksum) rawChecksum else computeChecksum(decodedBundle.payload)
        val fixedManifest = decodedBundle.manifest.copy(
            checksum = preservedOrRecomputedChecksum,
            counts = UrbexDbCounts(
                objects = decodedBundle.payload.objects.size,
                meshMessages = decodedBundle.payload.meshMessages.size,
                baseArticles = decodedBundle.payload.baseArticles.size,
                archiveItems = decodedBundle.payload.archiveItems.size
            )
        )
        return ParseUrbexDbResult.Valid(
            bundle = decodedBundle.copy(manifest = fixedManifest),
            warnings = warnings
        )
    }

    private fun stripNullEntries(obj: JsonObject): MutableMap<String, JsonElement> {
        val result = LinkedHashMap<String, JsonElement>(obj.size)
        for ((k, v) in obj) {
            when (v) {
                is kotlinx.serialization.json.JsonNull -> Unit
                is JsonObject -> result[k] = JsonObject(stripNullEntries(v))
                is JsonArray -> result[k] = JsonArray(
                    v.mapNotNull { elem ->
                        when (elem) {
                            is kotlinx.serialization.json.JsonNull -> null
                            is JsonObject -> JsonObject(stripNullEntries(elem))
                            else -> elem
                        }
                    }
                )
                else -> result[k] = v
            }
        }
        return result
    }

    private fun normalizeManifestJson(manifest: JsonObject): JsonObject {
        val clean = stripNullEntries(manifest)
        val countsObj = clean["counts"] as? JsonObject
        if (countsObj != null) {
            clean["counts"] = JsonObject(stripNullEntries(countsObj))
        }
        return JsonObject(clean)
    }

    private fun normalizeEnumField(
        map: MutableMap<String, JsonElement>,
        key: String,
        allowed: Set<String>,
        fallback: String
    ) {
        val raw = (map[key] as? JsonPrimitive)?.contentOrNull?.trim()?.uppercase(Locale.US)?.replace('-', '_')
        map[key] = JsonPrimitive(if (raw != null && raw in allowed) raw else fallback)
    }

    private fun normalizeLowerEnumField(
        map: MutableMap<String, JsonElement>,
        key: String,
        allowed: Set<String>,
        fallback: String
    ) {
        val raw = (map[key] as? JsonPrimitive)?.contentOrNull?.trim()?.lowercase(Locale.US)
        map[key] = JsonPrimitive(if (raw != null && raw in allowed) raw else fallback)
    }

    private fun normalizePayloadJson(payload: JsonObject, now: Long): JsonObject {
        val rawObjects = payload["objects"] as? JsonArray ?: JsonArray(emptyList())
        val normObjects = JsonArray(
            rawObjects.mapIndexedNotNull { idx, elem ->
                val obj = elem as? JsonObject ?: return@mapIndexedNotNull null
                normalizeObjectJson(obj, idx, now)
            }
        )

        val rawArchive = payload["archiveItems"] as? JsonArray ?: JsonArray(emptyList())
        val normArchive = JsonArray(
            rawArchive.mapIndexedNotNull { idx, elem ->
                val item = elem as? JsonObject ?: return@mapIndexedNotNull null
                normalizeArchiveJson(item, idx, now)
            }
        )

        val rawArticles = payload["baseArticles"] as? JsonArray ?: JsonArray(emptyList())
        val normArticles = JsonArray(
            rawArticles.mapIndexedNotNull { idx, elem ->
                val art = elem as? JsonObject ?: return@mapIndexedNotNull null
                normalizeArticleJson(art, idx, now)
            }
        )

        val rawMesh = payload["meshMessages"] as? JsonArray ?: JsonArray(emptyList())
        val normMesh = JsonArray(
            rawMesh.mapIndexedNotNull { idx, elem ->
                val msg = elem as? JsonObject ?: return@mapIndexedNotNull null
                normalizeMeshMessageJson(msg, idx, now)
            }
        )

        return buildJsonObject {
            put("objects", normObjects)
            put("meshMessages", normMesh)
            put("baseArticles", normArticles)
            put("archiveItems", normArchive)
            (payload["profile"] as? JsonObject)?.let { put("profile", normalizeProfileJson(it, now)) }
            (payload["settings"] as? JsonObject)?.let { put("settings", normalizeSettingsJson(it, now)) }
        }
    }

    private fun normalizeObjectJson(obj: JsonObject, idx: Int, now: Long): JsonObject? {
        val rawTitle = (obj["title"] as? JsonPrimitive)?.contentOrNull?.trim()
        val rawLat = (obj["lat"] as? JsonPrimitive)?.contentOrNull?.toDoubleOrNull()
        val rawLon = (obj["lon"] as? JsonPrimitive)?.contentOrNull?.toDoubleOrNull()
        if (rawTitle.isNullOrEmpty() || rawLat == null || rawLon == null || rawLat.isNaN() || rawLon.isNaN()) {
            return null
        }

        val normalized = stripNullEntries(uppercaseEnumsInObject(obj))
        normalized["lat"] = JsonPrimitive(rawLat)
        normalized["lon"] = JsonPrimitive(rawLon)
        normalized["title"] = JsonPrimitive(rawTitle)

        val rawId = (normalized["id"] as? JsonPrimitive)?.contentOrNull?.trim()
        if (rawId.isNullOrEmpty()) {
            normalized["id"] = JsonPrimitive("obj-manual-${now.toString(36)}-$idx")
        }
        val rawCategory = (normalized["category"] as? JsonPrimitive)?.contentOrNull
        normalized["category"] = JsonPrimitive(normalizeObjectCategory(rawCategory).name)
        normalizeEnumField(normalized, "status", setOf("VERIFIED", "UNVERIFIED", "CONTESTED", "HAZARDOUS"), "UNVERIFIED")
        normalizeEnumField(normalized, "securityLevel", setOf("NONE", "LOW", "MEDIUM", "HIGH"), "NONE")
        normalizeEnumField(normalized, "entryDifficulty", setOf("EASY", "MODERATE", "HARD", "TECHNICAL"), "MODERATE")

        val rawBuildingState = (normalized["buildingState"] as? JsonPrimitive)?.contentOrNull
        val cleanBuildingState = normalizeBuildingState(rawBuildingState)
        if (cleanBuildingState != null) {
            normalized["buildingState"] = JsonPrimitive(cleanBuildingState.name)
        } else {
            normalized.remove("buildingState")
        }

        val elevDouble = (normalized["elevationM"] as? JsonPrimitive)?.contentOrNull?.toDoubleOrNull()
        normalized["elevationM"] = JsonPrimitive(elevDouble?.let { kotlin.math.round(it).toInt() } ?: 0)

        if ((normalized["description"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["description"] = JsonPrimitive("Импортированный объект.")
        }
        if ((normalized["accessNotes"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["accessNotes"] = JsonPrimitive("Подходы уточняются на местности.")
        }
        if (normalized["hazards"] !is JsonArray) {
            normalized["hazards"] = JsonArray(emptyList())
        }
        if (normalized["customParams"] !is JsonArray) {
            normalized["customParams"] = JsonArray(emptyList())
        }
        if (normalized["zone"] !is JsonArray) {
            normalized["zone"] = JsonArray(emptyList())
        }
        if ((normalized["createdAt"] as? JsonPrimitive)?.contentOrNull?.toLongOrNull() == null) {
            normalized["createdAt"] = JsonPrimitive(now)
        }
        if ((normalized["updatedAt"] as? JsonPrimitive)?.contentOrNull?.toLongOrNull() == null) {
            normalized["updatedAt"] = JsonPrimitive(now)
        }
        if ((normalized["authorNodeId"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["authorNodeId"] = JsonPrimitive("!manual00")
        }
        val collectedPhotos = linkedSetOf<String>()
        val coverCandidate = (normalized["photoUri"] as? JsonPrimitive)?.contentOrNull
            ?: (normalized["photoUrl"] as? JsonPrimitive)?.contentOrNull
        if (!coverCandidate.isNullOrBlank()) {
            collectedPhotos.add(coverCandidate.trim())
        }
        listOf("photos", "photoUrls", "photoUris").forEach { key ->
            val arr = normalized[key] as? JsonArray
            arr?.forEach { elem ->
                val text = (elem as? JsonPrimitive)?.contentOrNull?.trim()
                if (!text.isNullOrEmpty()) {
                    collectedPhotos.add(text)
                }
            }
        }
        val orderedPhotos = collectedPhotos.toList()
        if (orderedPhotos.isNotEmpty()) {
            normalized["photoUri"] = JsonPrimitive(orderedPhotos.first())
            normalized["photos"] = JsonArray(orderedPhotos.map { JsonPrimitive(it) })
        } else {
            normalized.remove("photoUri")
            normalized["photos"] = JsonArray(emptyList())
        }
        val rawZoneColor = (normalized["zoneColor"] as? JsonPrimitive)?.contentOrNull
        val cleanZoneColor = normalizeZoneColor(rawZoneColor)
        if (cleanZoneColor != null) {
            normalized["zoneColor"] = JsonPrimitive(cleanZoneColor)
        } else {
            normalized.remove("zoneColor")
        }
        val rawIcon = (normalized["icon"] as? JsonPrimitive)?.contentOrNull
        val cleanIcon = normalizeObjectIcon(rawIcon)
        if (cleanIcon != null) {
            normalized["icon"] = JsonPrimitive(cleanIcon.name)
        } else {
            normalized.remove("icon")
        }
        val rawSubtype = (normalized["subtype"] as? JsonPrimitive)?.contentOrNull
        val cleanSubtype = normalizeObjectSubtype(rawSubtype)
        if (cleanSubtype != null) {
            normalized["subtype"] = JsonPrimitive(cleanSubtype)
        } else {
            normalized.remove("subtype")
        }
        val rawZoneStyle = (normalized["zoneStyle"] as? JsonPrimitive)?.contentOrNull
        normalized["zoneStyle"] = JsonPrimitive(normalizeZoneStyle(rawZoneStyle).name)
        val rawZonePattern = (normalized["zonePattern"] as? JsonPrimitive)?.contentOrNull
        val rawHatched = (normalized["zoneHatched"] as? JsonPrimitive)?.booleanOrNull ?: false
        val cleanPattern = normalizeZonePattern(rawZonePattern, rawHatched)
        normalized["zonePattern"] = JsonPrimitive(cleanPattern.name)
        normalized["zoneHatched"] = JsonPrimitive(cleanPattern != ZonePattern.NONE && cleanPattern != ZonePattern.NO_FILL)
        return JsonObject(normalized)
    }

    private fun normalizeArticleJson(art: JsonObject, idx: Int, now: Long): JsonObject? {
        val rawTitle = (art["title"] as? JsonPrimitive)?.contentOrNull?.trim()
        if (rawTitle.isNullOrEmpty()) return null
        val normalized = stripNullEntries(uppercaseEnumsInObject(art))
        normalized["title"] = JsonPrimitive(rawTitle)
        if ((normalized["id"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["id"] = JsonPrimitive("art-manual-${now.toString(36)}-$idx")
        }
        normalizeEnumField(normalized, "section", setOf("SAFETY", "NAVIGATION", "COMMS", "ARCHITECTURE", "FIELD_NOTE"), "FIELD_NOTE")
        if (normalized["summary"] !is JsonPrimitive) normalized["summary"] = JsonPrimitive("")
        if (normalized["content"] !is JsonPrimitive) normalized["content"] = JsonPrimitive("")
        if ((normalized["updatedAt"] as? JsonPrimitive)?.contentOrNull?.toLongOrNull() == null) {
            normalized["updatedAt"] = JsonPrimitive(now)
        }
        if ((normalized["pinned"] as? JsonPrimitive)?.booleanOrNull == null) {
            normalized["pinned"] = JsonPrimitive(false)
        }
        return JsonObject(normalized)
    }

    private fun normalizeMeshMessageJson(msg: JsonObject, idx: Int, now: Long): JsonObject? {
        val rawBody = (msg["body"] as? JsonPrimitive)?.contentOrNull ?: return null
        val normalized = stripNullEntries(uppercaseEnumsInObject(msg))
        normalized["body"] = JsonPrimitive(rawBody)
        if ((normalized["id"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["id"] = JsonPrimitive("msg-manual-${now.toString(36)}-$idx")
        }
        if ((normalized["channelId"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["channelId"] = JsonPrimitive("ch-general")
        }
        if ((normalized["senderNodeId"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["senderNodeId"] = JsonPrimitive("!unknown")
        }
        if ((normalized["senderCallsign"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["senderCallsign"] = JsonPrimitive("Узел")
        }
        normalizeEnumField(normalized, "kind", setOf("TEXT", "POSITION", "SOS", "CHAT", "TELEMETRY"), "TEXT")
        if ((normalized["timestamp"] as? JsonPrimitive)?.contentOrNull?.toLongOrNull() == null) {
            normalized["timestamp"] = JsonPrimitive(now)
        }
        if ((normalized["hopLimit"] as? JsonPrimitive)?.contentOrNull?.toIntOrNull() == null) {
            normalized["hopLimit"] = JsonPrimitive(3)
        }
        if ((normalized["acknowledged"] as? JsonPrimitive)?.booleanOrNull == null) {
            normalized["acknowledged"] = JsonPrimitive(false)
        }
        if (normalized["frameHex"] !is JsonPrimitive) {
            normalized["frameHex"] = JsonPrimitive("")
        }
        return JsonObject(normalized)
    }

    private fun normalizeArchiveJson(item: JsonObject, idx: Int, now: Long): JsonObject? {
        val rawTitle = (item["title"] as? JsonPrimitive)?.contentOrNull?.trim()
        if (rawTitle.isNullOrEmpty()) return null
        val normalized = stripNullEntries(uppercaseEnumsInObject(item))
        normalized["title"] = JsonPrimitive(rawTitle)
        if ((normalized["id"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["id"] = JsonPrimitive("arch-manual-${now.toString(36)}-$idx")
        }
        normalizeEnumField(normalized, "type", setOf("PHOTO", "VIDEO", "AUDIO", "NOTE", "DOCUMENT"), "NOTE")
        if ((normalized["mimeType"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["mimeType"] = JsonPrimitive("text/plain")
        }
        if ((normalized["sizeBytes"] as? JsonPrimitive)?.contentOrNull?.toLongOrNull() == null) {
            normalized["sizeBytes"] = JsonPrimitive(0L)
        }
        if (normalized["notes"] !is JsonPrimitive) {
            normalized["notes"] = JsonPrimitive("")
        }
        if ((normalized["createdAt"] as? JsonPrimitive)?.contentOrNull?.toLongOrNull() == null) {
            normalized["createdAt"] = JsonPrimitive(now)
        }
        if ((normalized["updatedAt"] as? JsonPrimitive)?.contentOrNull?.toLongOrNull() == null) {
            normalized["updatedAt"] = JsonPrimitive(now)
        }
        val contentUri = normalized["contentUri"] ?: normalized["dataUrl"]
        if (contentUri != null) {
            normalized["contentUri"] = contentUri
        }
        return JsonObject(normalized)
    }

    private fun normalizeProfileJson(profile: JsonObject, now: Long): JsonObject {
        val normalized = stripNullEntries(uppercaseEnumsInObject(profile))
        if ((normalized["id"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["id"] = JsonPrimitive("local")
        }
        if ((normalized["callsign"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["callsign"] = JsonPrimitive("Сокол-1")
        }
        if ((normalized["nodeId"] as? JsonPrimitive)?.contentOrNull.isNullOrBlank()) {
            normalized["nodeId"] = JsonPrimitive("!a48f20c1")
        }
        normalizeEnumField(normalized, "role", setOf("SCOUT", "CARTOGRAPHER", "COMMS", "ARCHIVIST"), "SCOUT")
        if (normalized["emergencyContact"] !is JsonPrimitive) {
            normalized["emergencyContact"] = JsonPrimitive("")
        }
        if (normalized["bio"] !is JsonPrimitive) {
            normalized["bio"] = JsonPrimitive("")
        }
        if ((normalized["updatedAt"] as? JsonPrimitive)?.contentOrNull?.toLongOrNull() == null) {
            normalized["updatedAt"] = JsonPrimitive(now)
        }
        return JsonObject(normalized)
    }

    private fun normalizeSettingsJson(settings: JsonObject, now: Long): JsonObject {
        val normalized = stripNullEntries(uppercaseEnumsInObject(settings))
        normalizeEnumField(normalized, "powerProfile", setOf("ECO", "BALANCED", "PRECISION", "MANUAL"), "BALANCED")
        normalizeEnumField(normalized, "coordinateFormat", setOf("DD", "DMS", "UTM"), "DD")
        normalizeEnumField(normalized, "mapLayer", setOf("SATELLITE", "OFFLINE_VECTOR"), "SATELLITE")
        normalizeEnumField(normalized, "defaultObjectsView", setOf("LIST", "COMPACT", "CARDS"), "CARDS")
        normalizeEnumField(normalized, "pdaOrientation", setOf("AUTO", "PORTRAIT", "LANDSCAPE"), "PORTRAIT")

        val cloudObj = normalized["cloudSync"] as? JsonObject
        if (cloudObj != null) {
            val cloud = stripNullEntries(cloudObj)
            normalizeLowerEnumField(cloud, "provider", setOf("none", "github_gist", "webdav", "local_folder", "custom_http"), "none")
            normalizeLowerEnumField(cloud, "conflictStrategy", setOf("skip_existing", "keep_newer", "overwrite"), "keep_newer")
            normalizeLowerEnumField(cloud, "lastSyncStatus", setOf("idle", "syncing", "success", "error"), "idle")
            normalized["cloudSync"] = JsonObject(cloud)
        }

        val channelsArr = normalized["radioChannels"] as? JsonArray
        if (channelsArr != null) {
            normalized["radioChannels"] = JsonArray(
                channelsArr.mapNotNull { elem ->
                    val ch = elem as? JsonObject ?: return@mapNotNull null
                    val c = stripNullEntries(ch)
                    val id = (c["id"] as? JsonPrimitive)?.contentOrNull
                    val name = (c["name"] as? JsonPrimitive)?.contentOrNull
                    val rx = (c["rxFreqMhz"] as? JsonPrimitive)?.contentOrNull
                    val tx = (c["txFreqMhz"] as? JsonPrimitive)?.contentOrNull
                    if (id.isNullOrBlank() || name.isNullOrBlank() || rx.isNullOrBlank() || tx.isNullOrBlank()) {
                        return@mapNotNull null
                    }
                    normalizeEnumField(c, "mode", setOf("NFM", "FM", "PMR446", "LPD", "DMR", "LORA", "AM"), "NFM")
                    normalizeEnumField(c, "toneMode", setOf("NONE", "CTCSS", "DCS", "DCS_INV"), "NONE")
                    normalizeEnumField(c, "powerLevel", setOf("LOW", "MID", "HIGH"), "LOW")
                    normalizeEnumField(c, "encryptionType", setOf("NONE", "SCRAMBLER", "ARC4", "AES128", "AES256"), "NONE")
                    JsonObject(c)
                }
            )
        }
        if ((normalized["updatedAt"] as? JsonPrimitive)?.contentOrNull?.toLongOrNull() == null) {
            normalized["updatedAt"] = JsonPrimitive(now)
        }
        return JsonObject(normalized)
    }

    private fun uppercaseEnumsInObject(obj: JsonObject): JsonObject {
        val map = LinkedHashMap<String, JsonElement>(obj.size)
        for ((k, v) in obj) {
            map[k] = when {
                k in ENUM_UPPER_KEYS && v is JsonPrimitive && v.isString ->
                    JsonPrimitive(v.content.uppercase(Locale.US))
                k in ENUM_LOWER_KEYS && v is JsonPrimitive && v.isString ->
                    JsonPrimitive(v.content.lowercase(Locale.US))
                v is JsonObject -> uppercaseEnumsInObject(v)
                v is JsonArray -> normalizeEnumsInArray(v)
                else -> v
            }
        }
        return JsonObject(map)
    }

    private fun normalizeEnumsInArray(arr: JsonArray): JsonArray {
        return JsonArray(
            arr.map { elem ->
                when (elem) {
                    is JsonObject -> uppercaseEnumsInObject(elem)
                    is JsonArray -> normalizeEnumsInArray(elem)
                    else -> elem
                }
            }
        )
    }

    fun buildTemplateJson(withHints: Boolean = false): String {
        if (!withHints) {
            return """
{
  "manifest": {
    "format": "urbex-t-db",
    "version": "1.0.0",
    "exportedAt": 1795000000000,
    "deviceNodeId": "!a48f20c1",
    "checksum": "manual",
    "counts": {
      "objects": 1,
      "meshMessages": 0,
      "baseArticles": 1,
      "archiveItems": 0
    }
  },
  "payload": {
    "objects": [
      {
        "id": "obj-tyumen-01",
        "title": "ТЭЦ-1 · Заброшенный мазутный корпус",
        "category": "industrial",
        "subtype": "ТЭЦ / котельная",
        "icon": "boiler",
        "status": "verified",
        "buildingState": "abandoned_solid",
        "lat": 57.15224,
        "lon": 65.52723,
        "elevationM": 76,
        "description": "Кирпичный производственный корпус, сохранились мостовые краны и техническая галерея.",
        "accessNotes": "Подход со стороны старой ж/д ветки, забор частично отсутствует.",
        "hazards": [
          "Открытые люки",
          "Ржавые перекрытия"
        ],
        "photoUrl": "https://example.com/photo-1.jpg",
        "photos": [
          "https://example.com/photo-1.jpg",
          "https://example.com/photo-2.jpg"
        ],
        "securityLevel": "low",
        "entryDifficulty": "moderate",
        "floorsOrDepth": "3 этажа + подвал -4 м",
        "customParams": [
          { "key": "Год постройки", "value": "1962" },
          { "key": "O2", "value": "20.8%" }
        ],
        "zone": [
          { "lat": 57.1525, "lon": 65.5268 },
          { "lat": 57.1525, "lon": 65.5277 },
          { "lat": 57.1519, "lon": 65.5277 },
          { "lat": 57.1519, "lon": 65.5268 }
        ],
        "zoneColor": "#38BDF8",
        "zoneStyle": "dashed",
        "zonePattern": "hatch",
        "zoneHatched": true,
        "createdAt": 1795000000000,
        "updatedAt": 1795000000000,
        "authorNodeId": "!a48f20c1"
      }
    ],
    "meshMessages": [],
    "baseArticles": [
      {
        "id": "art-manual-01",
        "title": "Секторная сводка по региону",
        "section": "safety",
        "summary": "Краткая памятка по объекту и точкам эвакуации.",
        "content": "Проверять перекрытия, фиксировать аварийные выходы на карте.",
        "updatedAt": 1795000000000,
        "pinned": true
      }
    ],
    "archiveItems": []
  }
}
            """.trimIndent()
        }

        return """
/* ============================================================================
 * ПРАВИЛА СОЗДАНИЯ БАЗЫ ДАННЫХ URBEX-T (.urbexdb v1.0.0)
 * ============================================================================
 * 1. Кодировка файла: UTF-8, расширение: .urbexdb (поддерживается в Web и Android).
 * 2. Синтаксис: стандартный JSON + строчные // и блочные комментарии (удаляются при импорте).
 *    НЕ оставляйте лишних запятых после последнего поля перед "}" или "]".
 * 3. Контрольная сумма: для ручных файлов и генераторов ставьте "checksum": "manual".
 *    При импорте приложение само пересчитает хэш FNV-1a+DJB2 и счётчики counts.
 * 4. Обязательные поля объекта в payload.objects[]:
 *    - "title" (строка) — отображаемое название точки;
 *    - "lat", "lon" (числа WGS-84) — широта [-90..90] и долгота [-180..180].
 *    Остальные поля имеют безопасные значения по умолчанию (id сгенерируется сам).
 * 5. Фотографии: можно указать обложку "photoUrl" / "photoUri" И/ИЛИ массив "photos": [...].
 *    Допускаются HTTPS-ссылки, локальные URI или Data URI (data:image/jpeg;base64,...).
 * 6. Зона на карте ("zone"): массив >= 3 точек {"lat": ..., "lon": ...} по контуру.
 *    Можно задать цвет ("zoneColor": "#RRGGBB"), стиль ("zoneStyle") и штриховку ("zoneHatched").
 * 7. Время ("exportedAt", "createdAt", "updatedAt"): Unix timestamp в миллисекундах (ms).
 * 8. Дополнительные таблицы: "baseArticles", "archiveItems", "meshMessages", "profile",
 *    "settings" необязательны — при отсутствии подставятся безопасные значения по умолчанию.
 * ============================================================================ */
{
  // Метаданные контейнера .urbexdb — обязательный заголовок файла
  "manifest": {
    "format": "urbex-t-db",          // Обязательный идентификатор формата (не менять)
    "version": "1.0.0",              // Версия схемы (поддерживаются все 1.x)
    "exportedAt": 1795000000000,     // Время сборки файла (Unix ms)
    "deviceNodeId": "!a48f20c1",     // Meshtastic HEX ID автора/терминала (формат !<8 hex>)
    "checksum": "manual",            // "manual" отключает строгую сверку и включает авто-хэш при импорте
    "counts": {                      // Сводные счётчики таблиц (при импорте уточняются автоматически)
      "objects": 1,
      "meshMessages": 0,
      "baseArticles": 1,
      "archiveItems": 0
    }
  },

  // Основные таблицы базы данных
  "payload": {
    // Реестр объектов на карте и в каталоге
    "objects": [
      {
        "id": "obj-tyumen-01",       // Уникальный ID объекта (используется при слиянии без дублей)
        "title": "ТЭЦ-1 · Заброшенный мазутный корпус", // Название объекта (ОБЯЗАТЕЛЬНО)
        "category": "industrial",    // Категория: industrial | bunker | civilian | infrastructure | underground | military | energy | medical | transport | hydro | mining | ruins
        "subtype": "ТЭЦ / котельная", // Подтип сооружения (опционально, произвольная строка или пресет категории)
        "icon": "boiler",            // Иконка объекта (96 вариантов): factory | bunker | building | tower | tunnel | warehouse | power | boiler | water | fuel | radar | radiation | hazard | skull | observation | gate | crane | hospital | airfield | port | shaft | workshop | camera | pin | military | silo | lab | biohazard | antenna | train | bridge | dam | monument | school | hotel | ruins | shelter | fire | compass | stash | substation | cooling | cistern | elevator | hangar | checkpoint | barracks | range | searchlight | munition | metro | vent | drainage | catacomb | vault | depot | bridge_rail | pier | lighthouse | quarry | mine_cart | oil_rig | pipeline | morgue | sanatorium | church | castle | theater | stadium | mall | generator | evac | water_tower | satellite_dish | datacenter | archive_vault | bus_depot | truck_yard | parking | signpost | perimeter | transformer | cold_storage | observatory | reactor | clinic | boiler_gauge | telemetry | siren | wifi_node | machinery | demolition | trail | vehicle_graveyard | control_room | alarm_post
        "status": "verified",        // Статус: verified | unverified | contested | hazardous
        "buildingState": "abandoned_solid", // Состояние здания (опционально): intact | good_preserved | mothballed | active_guarded | reconstructed | unfinished | abandoned_solid | stripped | partially_damaged | dilapidated | sealed | flooded | burned | ruined | collapsed | under_demolition
        "lat": 57.15224,             // Широта WGS-84 (ОБЯЗАТЕЛЬНО, число)
        "lon": 65.52723,             // Долгота WGS-84 (ОБЯЗАТЕЛЬНО, число)
        "elevationM": 76,            // Высота над уровнем моря в метрах (по умолчанию 0)
        "description": "Кирпичный производственный корпус, сохранились мостовые краны и техническая галерея.", // Подробное описание состояния
        "accessNotes": "Подход со стороны старой ж/д ветки, забор частично отсутствует.", // Маршрут подхода и точки входа
        "hazards": [                 // Список опасностей и рисков (массив строк)
          "Открытые люки",
          "Ржавые перекрытия"
        ],
        "photoUrl": "https://example.com/photo-1.jpg", // Главное фото / обложка (совместимо с Android "photoUri")
        "photos": [                  // Галерея фото объекта (первое фото становится обложкой, остальные в карусели)
          "https://example.com/photo-1.jpg",
          "https://example.com/photo-2.jpg"
        ],
        "securityLevel": "low",      // Охрана: none | low | medium | high
        "entryDifficulty": "moderate", // Доступ: easy | moderate | hard | technical
        "floorsOrDepth": "3 этажа + подвал -4 м", // Этажность или глубина (опционально)
        "customParams": [            // Произвольные полевые замеры и характеристики {key, value}
          { "key": "Год постройки", "value": "1962" },
          { "key": "O2", "value": "20.8%" }
        ],
        "zone": [                    // Полигон зоны объекта на карте (минимум 3 вершины)
          { "lat": 57.1525, "lon": 65.5268 },
          { "lat": 57.1525, "lon": 65.5277 },
          { "lat": 57.1519, "lon": 65.5277 },
          { "lat": 57.1519, "lon": 65.5268 }
        ],
        "zoneColor": "#38BDF8",      // Цвет зоны в HEX (#RRGGBB). Удалите поле или null — цвет возьмётся по статусу
        "zoneStyle": "dashed",       // Стиль границы: solid | dashed | dense_dash | dotted | dash_dot | morse | long_dash | double_line | double_dashed | bold | glow | neon_dash | outline | dashed_outline | double_outline | glow_outline
        "zonePattern": "hatch",      // Узор заливки: none | no_fill | hatch | reverse_hatch | cross_hatch | grid | dots | dense_dots | vertical | horizontal | brick | hex_grid | waves | chevrons | hazard_stripes
        "zoneHatched": true,         // Совместимость со старыми версиями (true если узор != none и != no_fill)
        "createdAt": 1795000000000,  // Дата создания записи (Unix ms)
        "updatedAt": 1795000000000,  // Дата последнего изменения (Unix ms, влияет на стратегию слияния keep_newer)
        "authorNodeId": "!a48f20c1"  // ID узла, добавившего объект
      }
    ],

    // Журнал сообщений Meshtastic (для ручных баз обычно оставляют [])
    "meshMessages": [],

    // База знаний сектора (инструкции, сводки, памятки)
    "baseArticles": [
      {
        "id": "art-manual-01",       // Уникальный ID статьи
        "title": "Секторная сводка по региону", // Заголовок статьи
        "section": "safety",         // Раздел: safety | navigation | comms | architecture | field_note
        "summary": "Краткая памятка по объекту и точкам эвакуации.", // Короткий анонс для списка
        "content": "Проверять перекрытия, фиксировать аварийные выходы на карте.", // Полный текст заметки
        "updatedAt": 1795000000000,  // Время обновления (Unix ms)
        "pinned": true               // Закрепить статью вверху списка (true | false)
      }
    ],

    // Полевой архив (привязанные фото, заметки, документы: type = photo | video | audio | note | document)
    "archiveItems": []
  }
}
        """.trimIndent()
    }

    val SCHEMA_DOCS: List<SchemaSectionDoc> = listOf(
        SchemaSectionDoc(
            section = "manifest (заголовок файла .urbexdb)",
            fields = listOf(
                SchemaFieldDoc("format", "\"urbex-t-db\"", "Обязательный идентификатор формата."),
                SchemaFieldDoc("version", "\"1.0.0\"", "Мажорная версия схемы (поддерживается v1.x)."),
                SchemaFieldDoc("checksum", "\"uxdb-...\" | \"manual\"", "Хэш FNV-1a+DJB2 или \"manual\" при ручном создании файла."),
                SchemaFieldDoc("deviceNodeId", "string", "ID узла-источника, например \"!a48f20c1\"."),
                SchemaFieldDoc("exportedAt", "number (ms)", "Unix timestamp в миллисекундах.")
            )
        ),
        SchemaSectionDoc(
            section = "payload.objects[] (точки объектов)",
            fields = listOf(
                SchemaFieldDoc("id, title", "string", "Уникальный ID и название объекта (обязательно)."),
                SchemaFieldDoc("lat, lon, elevationM", "number", "Координаты WGS-84 (-90..90, -180..180) и высота в метрах."),
                SchemaFieldDoc("category", "enum", "industrial | bunker | civilian | infrastructure | underground | military | energy | medical | transport | hydro | mining | ruins"),
                SchemaFieldDoc("subtype", "string?", "Необязательный подтип сооружения (например: \"Бомбоубежище ЗС ГО\", \"Градирня\")."),
                SchemaFieldDoc("icon", "enum?", "Иконка маркера (96 видов): factory, bunker, building, tower, tunnel, warehouse, power, boiler, water, fuel, radar, radiation, hazard, skull, observation, gate, crane, hospital, airfield, port, shaft, workshop, camera, pin, military, silo, lab, biohazard, antenna, train, bridge, dam, monument, school, hotel, ruins, shelter, fire, compass, stash, substation, cooling, cistern, elevator, hangar, checkpoint, barracks, range, searchlight, munition, metro, vent, drainage, catacomb, vault, depot, bridge_rail, pier, lighthouse, quarry, mine_cart, oil_rig, pipeline, morgue, sanatorium, church, castle, theater, stadium, mall, generator, evac, water_tower, satellite_dish, datacenter, archive_vault, bus_depot, truck_yard, parking, signpost, perimeter, transformer, cold_storage, observatory, reactor, clinic, boiler_gauge, telemetry, siren, wifi_node, machinery, demolition, trail, vehicle_graveyard, control_room, alarm_post."),
                SchemaFieldDoc("status", "enum", "verified | unverified | contested | hazardous"),
                SchemaFieldDoc("buildingState", "enum?", "Состояние здания (16): intact | good_preserved | mothballed | active_guarded | reconstructed | unfinished | abandoned_solid | stripped | partially_damaged | dilapidated | sealed | flooded | burned | ruined | collapsed | under_demolition."),
                SchemaFieldDoc("securityLevel", "enum", "none | low | medium | high"),
                SchemaFieldDoc("entryDifficulty", "enum", "easy | moderate | hard | technical"),
                SchemaFieldDoc("floorsOrDepth", "string?", "Например: \"-14 м / 2 яруса\"."),
                SchemaFieldDoc("photoUri / photoUrl", "string?", "Главное фото (обложка): https://... или локальный URI/dataURL."),
                SchemaFieldDoc("photos / photoUrls", "string[]?", "Несколько фотографий объекта (обложка + доп. снимки)."),
                SchemaFieldDoc("hazards", "string[]", "Список опасностей и факторов риска."),
                SchemaFieldDoc("customParams", "{key, value}[]", "Доп. замеры (газы, радиация, год и т. д.)."),
                SchemaFieldDoc("zone", "{lat, lon}[]", "Полигон периметра объекта (≥3 точек)."),
                SchemaFieldDoc("zoneColor", "string?", "Ручной HEX-цвет зоны (#RRGGBB) или null (авто по статусу)."),
                SchemaFieldDoc("zoneStyle", "enum", "Стиль границы зоны: solid | dashed | dense_dash | dotted | dash_dot | morse | long_dash | double_line | double_dashed | bold | glow | neon_dash | outline | dashed_outline | double_outline | glow_outline."),
                SchemaFieldDoc("zonePattern", "enum?", "Узор заливки зоны: none | no_fill | hatch | reverse_hatch | cross_hatch | grid | dots | dense_dots | vertical | horizontal | brick | hex_grid | waves | chevrons | hazard_stripes."),
                SchemaFieldDoc("zoneHatched", "boolean?", "Совместимость: включает диагональную штриховку, если zonePattern не задан.")
            )
        ),
        SchemaSectionDoc(
            section = "Прочие таблицы payload",
            fields = listOf(
                SchemaFieldDoc("baseArticles[]", "BaseArticle[]", "Статьи базы знаний (section: safety | navigation | comms | architecture | field_note)."),
                SchemaFieldDoc("archiveItems[]", "ArchiveItem[]", "Фото, заметки и документы (type: photo | video | audio | note | document)."),
                SchemaFieldDoc("meshMessages[]", "MeshMessage[]", "Журнал пакетов Meshtastic (можно оставить [])."),
                SchemaFieldDoc("profile, settings", "object?", "Необязательны для ручных файлов — подставятся значения по умолчанию.")
            )
        )
    )
}
