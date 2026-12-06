package com.urbext.feature.objects

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyGridState
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.itemsIndexed
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.ContentCopy
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.LocationOn
import androidx.compose.material.icons.filled.OpenWith
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.ZoomIn
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import coil.compose.AsyncImage
import coil.request.ImageRequest
import com.urbext.core.geo.GeoUtils
import com.urbext.core.location.AdaptiveLocationClient
import com.urbext.core.ui.ObjectEditorDialog
import com.urbext.core.ui.ObjectEditorDraft
import com.urbext.core.ui.PhotoZoomDialog
import com.urbext.core.ui.UrbexColors
import com.urbext.core.ui.UrbexCompactInputField
import com.urbext.core.ui.UrbexDropdownField
import com.urbext.core.ui.UrbexDropdownOption
import com.urbext.core.ui.UrbexOutlineButton
import com.urbext.core.ui.color
import com.urbext.core.ui.urbexBounceClick
import com.urbext.core.ui.urbexCardGlow
import com.urbext.core.ui.urbexGlow
import com.urbext.core.ui.urbexTileEnter
import com.urbext.core.ui.vector
import com.urbext.domain.model.AppSettings
import com.urbext.domain.model.BuildingState
import com.urbext.domain.model.ObjectIcon
import com.urbext.domain.model.ObjectsViewMode
import com.urbext.domain.model.OperatorRole
import com.urbext.domain.model.PowerProfile
import com.urbext.domain.model.ReliabilityStatus
import com.urbext.domain.model.UrbexObject
import com.urbext.domain.model.UserProfile
import com.urbext.domain.model.WorkspaceState
import com.urbext.domain.model.ZonePattern
import com.urbext.domain.model.ZoneStyle
import com.urbext.domain.model.allPhotos
import com.urbext.domain.model.effectiveIcon
import com.urbext.domain.model.effectiveZoneColor
import com.urbext.domain.model.effectiveZonePattern
import com.urbext.domain.repository.ObjectRepository
import com.urbext.domain.repository.ProfileRepository
import com.urbext.domain.repository.SettingsRepository
import com.urbext.domain.repository.WorkspaceRepository
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.launch
import java.util.Locale

private data class ZoomGalleryState(
    val photos: List<String>,
    val initialIndex: Int,
    val title: String
)

@Composable
fun ObjectsScreen(
    objectRepository: ObjectRepository,
    settingsRepository: SettingsRepository,
    profileRepository: ProfileRepository,
    workspaceRepository: WorkspaceRepository? = null,
    initialSelectedId: String? = null,
    onActiveObjectChange: (String?) -> Unit = {},
    resumedEditorDraft: ObjectEditorDraft? = null,
    onConsumeResumedEditorDraft: () -> Unit = {},
    onEditZoneOnMap: (UrbexObject) -> Unit = {},
    onFocusOnMap: (UrbexObject) -> Unit = {},
    onMovePointOnMap: (UrbexObject) -> Unit = {},
    onMovePointFromEditor: (ObjectEditorDraft) -> Unit = {},
    bottomContentPadding: Dp = 0.dp
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val cfg = LocalConfiguration.current
    val isLandscape = cfg.screenWidthDp > cfg.screenHeightDp
    var query by rememberSaveable { mutableStateOf("") }
    var statusFilterName by rememberSaveable { mutableStateOf<String?>(null) }
    var viewModeOverrideName by rememberSaveable { mutableStateOf<String?>(null) }
    val statusFilter = statusFilterName?.let { name -> ReliabilityStatus.entries.firstOrNull { it.name == name } }
    val viewModeOverride = viewModeOverrideName?.let { name -> ObjectsViewMode.entries.firstOrNull { it.name == name } }
    val setStatusFilter: (ReliabilityStatus?) -> Unit = { statusFilterName = it?.name }
    val setViewModeOverride: (ObjectsViewMode?) -> Unit = { viewModeOverrideName = it?.name }

    var activeObjectId by remember { mutableStateOf(initialSelectedId) }
    var confirmDeleteId by remember { mutableStateOf<String?>(null) }
    val setActiveObject: (String?) -> Unit = { id ->
        activeObjectId = id
        confirmDeleteId = null
        onActiveObjectChange(id)
    }
    var editingTarget by remember { mutableStateOf<UrbexObject?>(null) }
    var showCreateDialog by remember { mutableStateOf(false) }
    var resumedDraftState by remember { mutableStateOf<ObjectEditorDraft?>(null) }
    var zoomedGallery by remember { mutableStateOf<ZoomGalleryState?>(null) }

    val allObjectsFlow = remember(objectRepository) { objectRepository.observeObjects() }
    val initialAllObjects = remember(allObjectsFlow) {
        @Suppress("UNCHECKED_CAST")
        (allObjectsFlow as? StateFlow<List<UrbexObject>>)?.value ?: emptyList()
    }
    val allObjects by allObjectsFlow.collectAsStateWithLifecycle(initialValue = initialAllObjects)

    val settingsFlow = remember(settingsRepository) { settingsRepository.observeSettings() }
    val initialSettings = remember(settingsFlow) {
        @Suppress("UNCHECKED_CAST")
        (settingsFlow as? StateFlow<AppSettings>)?.value ?: AppSettings()
    }
    val settings by settingsFlow.collectAsStateWithLifecycle(initialValue = initialSettings)
    val viewMode = viewModeOverride ?: settings.defaultObjectsView

    val profileFlow = remember(profileRepository) { profileRepository.observeProfile() }
    val initialProfile = remember(profileFlow) {
        @Suppress("UNCHECKED_CAST")
        (profileFlow as? StateFlow<UserProfile>)?.value
            ?: UserProfile("local", "Сокол-1", "!a48f20c1", OperatorRole.SCOUT, "", "", 0L)
    }
    val profile by profileFlow.collectAsStateWithLifecycle(initialValue = initialProfile)

    val workspacesFlow = remember(workspaceRepository) { workspaceRepository?.observeWorkspaces() ?: flowOf(WorkspaceState()) }
    val initialWorkspaces = remember(workspacesFlow) {
        @Suppress("UNCHECKED_CAST")
        (workspacesFlow as? StateFlow<WorkspaceState>)?.value ?: WorkspaceState()
    }
    val workspaceState by workspacesFlow.collectAsStateWithLifecycle(initialValue = initialWorkspaces)

    val sourcesFlow = remember(workspaceRepository) { workspaceRepository?.observeObjectSources() ?: flowOf(emptyMap()) }
    val initialSources = remember(sourcesFlow) {
        @Suppress("UNCHECKED_CAST")
        (sourcesFlow as? StateFlow<Map<String, com.urbext.domain.model.DbItemSource>>)?.value ?: emptyMap()
    }
    val objectSources by sourcesFlow.collectAsStateWithLifecycle(initialValue = initialSources)
    val isMultiMounted = workspaceState.mountedDbIds.size > 1

    val objects = remember(allObjects, statusFilter, query) {
        val trimmed = query.trim().lowercase(Locale.getDefault())
        if (statusFilter == null && trimmed.isEmpty()) {
            allObjects
        } else {
            allObjects.filter { item ->
                if (statusFilter != null && item.status != statusFilter) return@filter false
                if (trimmed.isNotEmpty()) {
                    val match = item.title.lowercase(Locale.getDefault()).contains(trimmed) ||
                        item.description.lowercase(Locale.getDefault()).contains(trimmed) ||
                        item.accessNotes.lowercase(Locale.getDefault()).contains(trimmed) ||
                        item.subtype?.lowercase(Locale.getDefault())?.contains(trimmed) == true ||
                        item.buildingState?.label?.lowercase(Locale.getDefault())?.contains(trimmed) == true ||
                        item.category.label.lowercase(Locale.getDefault()).contains(trimmed)
                    if (!match) return@filter false
                }
                true
            }
        }
    }

    val locationClient = remember(context) { AdaptiveLocationClient(context) }
    var currentFix by remember { mutableStateOf(locationClient.getLastKnownFixOrDefault()) }
    val hasLocationPermission = remember(context) {
        ContextCompat.checkSelfPermission(context, Manifest.permission.ACCESS_FINE_LOCATION) ==
            PackageManager.PERMISSION_GRANTED
    }

    LaunchedEffect(hasLocationPermission, settings.powerProfile) {
        if (hasLocationPermission && settings.powerProfile != PowerProfile.MANUAL) {
            locationClient.observeLocationUpdates(settings.powerProfile).collect { fix ->
                if (GeoUtils.haversineDistanceMeters(currentFix.lat, currentFix.lon, fix.lat, fix.lon) >= 5.0) {
                    currentFix = fix
                }
            }
        }
    }

    LaunchedEffect(initialSelectedId) {
        if (activeObjectId != initialSelectedId) {
            activeObjectId = initialSelectedId
            confirmDeleteId = null
        }
    }

    LaunchedEffect(resumedEditorDraft) {
        val draft = resumedEditorDraft
        if (draft != null) {
            resumedDraftState = draft
            val targetObj = draft.editingObject
            if (targetObj != null) {
                setActiveObject(targetObj.id)
                editingTarget = targetObj
                showCreateDialog = false
            } else {
                editingTarget = null
                showCreateDialog = true
            }
            onConsumeResumedEditorDraft()
        }
    }

    LaunchedEffect(settings.editorEnabled) {
        if (!settings.editorEnabled) {
            showCreateDialog = false
            editingTarget = null
            resumedDraftState = null
            confirmDeleteId = null
        }
    }

    var visibleLimit by remember(settings.pageSize, query, statusFilter) {
        mutableIntStateOf(settings.pageSize.coerceAtLeast(8))
    }
    val paginated = remember(objects, visibleLimit) {
        objects.take(visibleLimit)
    }

    val inspecting = remember(allObjects, activeObjectId) {
        activeObjectId?.let { id -> allObjects.firstOrNull { it.id == id } }
    }
    val waitingForPendingObject = activeObjectId != null && inspecting == null && allObjects.isEmpty()

    val listGridState = rememberSaveable(saver = LazyGridState.Saver) { LazyGridState() }
    val compactGridState = rememberSaveable(saver = LazyGridState.Saver) { LazyGridState() }
    val cardsGridState = rememberSaveable(saver = LazyGridState.Saver) { LazyGridState() }

    BackHandler(enabled = inspecting != null) {
        setActiveObject(null)
    }

    if (waitingForPendingObject) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(UrbexColors.Background)
        )
    } else AnimatedContent(
        targetState = inspecting,
        contentKey = { it?.id },
        transitionSpec = {
            if (targetState != null) {
                (slideInHorizontally(tween(220, easing = FastOutSlowInEasing)) { it / 6 } + fadeIn(tween(200)))
                    .togetherWith(slideOutHorizontally(tween(180)) { -it / 8 } + fadeOut(tween(160)))
            } else {
                (slideInHorizontally(tween(200, easing = FastOutSlowInEasing)) { -it / 6 } + fadeIn(tween(180)))
                    .togetherWith(slideOutHorizontally(tween(180)) { it / 6 } + fadeOut(tween(160)))
            }
        },
        label = "ObjectsDetailTransition"
    ) { obj ->
        if (obj != null) {
            val distM = GeoUtils.haversineDistanceMeters(currentFix.lat, currentFix.lon, obj.lat, obj.lon)
            val azimuth = GeoUtils.bearingDegrees(currentFix.lat, currentFix.lon, obj.lat, obj.lon)
            val objPhotos = remember(obj.id, obj.photoUri, obj.photos) { obj.allPhotos() }
            var activePhotoIdx by rememberSaveable(obj.id) { mutableIntStateOf(0) }
            val safePhotoIdx = activePhotoIdx.coerceIn(0, (objPhotos.size - 1).coerceAtLeast(0))
            val detailScrollState = rememberSaveable(obj.id, saver = ScrollState.Saver) { ScrollState(0) }

            // Full-area Object Detail View (2-column tactical dossier in landscape)
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .background(UrbexColors.Background)
                    .verticalScroll(detailScrollState)
                    .padding(
                        start = if (isLandscape) 10.dp else 16.dp,
                        top = if (isLandscape) 8.dp else 16.dp,
                        end = if (isLandscape) 10.dp else 16.dp,
                        bottom = (if (isLandscape) 10.dp else 16.dp) + bottomContentPadding
                    ),
                verticalArrangement = Arrangement.spacedBy(if (isLandscape) 10.dp else 14.dp)
            ) {
                // Top Action Bar (uniform height, single-line labels, never wraps "Удалить" across lines)
                val topBtnHeight = if (isLandscape) 34.dp else 38.dp
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .urbexTileEnter(0, offsetDp = 8.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Row(
                        modifier = Modifier
                            .height(topBtnHeight)
                            .clip(RoundedCornerShape(8.dp))
                            .background(UrbexColors.Surface, RoundedCornerShape(8.dp))
                            .border(1.dp, UrbexColors.Border, RoundedCornerShape(8.dp))
                            .urbexBounceClick(0.95f) {
                                setActiveObject(null)
                            }
                            .padding(horizontal = if (isLandscape) 10.dp else 11.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Назад", tint = UrbexColors.TextPrimary, modifier = Modifier.size(15.dp))
                        Text(
                            text = if (isLandscape) "К списку объектов" else "К списку",
                            color = UrbexColors.TextPrimary,
                            fontSize = if (isLandscape) 12.sp else 13.sp,
                            fontWeight = FontWeight.Medium,
                            maxLines = 1,
                            softWrap = false,
                            overflow = TextOverflow.Ellipsis
                        )
                    }

                    Spacer(modifier = Modifier.weight(1f))

                    if (settings.editorEnabled) {
                        Row(
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Row(
                                modifier = Modifier
                                    .height(topBtnHeight)
                                    .clip(RoundedCornerShape(8.dp))
                                    .background(UrbexColors.Surface, RoundedCornerShape(8.dp))
                                    .border(1.dp, UrbexColors.Border, RoundedCornerShape(8.dp))
                                    .urbexBounceClick(0.95f) { editingTarget = obj }
                                    .padding(horizontal = 10.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(5.dp)
                            ) {
                                Icon(Icons.Default.Edit, contentDescription = "Редактировать", tint = UrbexColors.TextPrimary, modifier = Modifier.size(14.dp))
                                Text(
                                    text = "Редактировать",
                                    color = UrbexColors.TextPrimary,
                                    fontSize = 12.sp,
                                    fontWeight = FontWeight.Medium,
                                    maxLines = 1,
                                    softWrap = false
                                )
                            }

                            if (isLandscape || cfg.screenWidthDp >= 430) {
                                Row(
                                    modifier = Modifier
                                        .height(topBtnHeight)
                                        .urbexGlow(UrbexColors.Danger, radius = 12.dp, cornerRadius = 8.dp, alpha = 0.24f)
                                        .clip(RoundedCornerShape(8.dp))
                                        .background(UrbexColors.DangerSoft.copy(alpha = 0.45f), RoundedCornerShape(8.dp))
                                        .border(1.dp, UrbexColors.Danger.copy(alpha = 0.55f), RoundedCornerShape(8.dp))
                                        .urbexBounceClick(0.95f) {
                                            if (settings.confirmBeforeDelete) {
                                                confirmDeleteId = obj.id
                                            } else {
                                                scope.launch {
                                                    objectRepository.deleteObject(obj.id)
                                                    setActiveObject(null)
                                                }
                                            }
                                        }
                                        .padding(horizontal = 10.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(4.dp)
                                ) {
                                    Icon(Icons.Default.Delete, contentDescription = "Удалить", tint = UrbexColors.Danger, modifier = Modifier.size(14.dp))
                                    Text(
                                        text = "Удалить",
                                        color = UrbexColors.Danger,
                                        fontSize = 12.sp,
                                        fontWeight = FontWeight.Medium,
                                        maxLines = 1,
                                        softWrap = false
                                    )
                                }
                            } else {
                                Box(
                                    modifier = Modifier
                                        .size(topBtnHeight)
                                        .urbexGlow(UrbexColors.Danger, radius = 12.dp, cornerRadius = 8.dp, alpha = 0.24f)
                                        .clip(RoundedCornerShape(8.dp))
                                        .background(UrbexColors.DangerSoft.copy(alpha = 0.45f), RoundedCornerShape(8.dp))
                                        .border(1.dp, UrbexColors.Danger.copy(alpha = 0.55f), RoundedCornerShape(8.dp))
                                        .urbexBounceClick(0.94f) {
                                            if (settings.confirmBeforeDelete) {
                                                confirmDeleteId = obj.id
                                            } else {
                                                scope.launch {
                                                    objectRepository.deleteObject(obj.id)
                                                    setActiveObject(null)
                                                }
                                            }
                                        },
                                    contentAlignment = Alignment.Center
                                ) {
                                    Icon(Icons.Default.Delete, contentDescription = "Удалить объект", tint = UrbexColors.Danger, modifier = Modifier.size(16.dp))
                                }
                            }
                        }
                    }
                }

                // Delete Confirmation Banner
                AnimatedVisibility(
                    visible = settings.editorEnabled && confirmDeleteId == obj.id,
                    enter = fadeIn(tween(160)) + expandVertically(tween(160)),
                    exit = fadeOut(tween(130)) + shrinkVertically(tween(130))
                ) {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .urbexGlow(UrbexColors.Danger, radius = 12.dp, cornerRadius = 10.dp, alpha = 0.24f)
                            .background(UrbexColors.DangerSoft, RoundedCornerShape(10.dp))
                            .border(1.dp, UrbexColors.Danger.copy(alpha = 0.6f), RoundedCornerShape(10.dp))
                            .padding(10.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(
                            text = "Удалить объект из локальной базы?",
                            color = Color(0xFFF1ACA7),
                            fontSize = 12.sp,
                            modifier = Modifier.weight(1f)
                        )
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            Text(
                                text = "Отмена",
                                color = UrbexColors.TextPrimary,
                                fontSize = 12.sp,
                                modifier = Modifier
                                    .background(UrbexColors.Elevated, RoundedCornerShape(6.dp))
                                    .urbexBounceClick(0.95f) { confirmDeleteId = null }
                                    .padding(horizontal = 10.dp, vertical = 6.dp)
                            )
                            Text(
                                text = "Удалить",
                                color = UrbexColors.Background,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.SemiBold,
                                modifier = Modifier
                                    .urbexGlow(UrbexColors.Danger, radius = 10.dp, cornerRadius = 6.dp, alpha = 0.30f)
                                    .background(UrbexColors.Danger, RoundedCornerShape(6.dp))
                                    .urbexBounceClick(0.95f) {
                                        scope.launch {
                                            objectRepository.deleteObject(obj.id)
                                            setActiveObject(null)
                                        }
                                    }
                                    .padding(horizontal = 10.dp, vertical = 6.dp)
                            )
                        }
                    }
                }

                // Header Metadata
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Box(
                        modifier = Modifier
                            .size(if (isLandscape) 38.dp else 44.dp)
                            .urbexGlow(color = obj.status.color(), radius = 12.dp, cornerRadius = 10.dp, alpha = 0.24f)
                            .background(UrbexColors.Surface, RoundedCornerShape(10.dp))
                            .border(1.dp, obj.status.color().copy(alpha = 0.55f), RoundedCornerShape(10.dp)),
                        contentAlignment = Alignment.Center
                    ) {
                        Icon(
                            imageVector = obj.effectiveIcon().vector(),
                            contentDescription = obj.effectiveIcon().label,
                            tint = obj.status.color(),
                            modifier = Modifier.size(if (isLandscape) 20.dp else 23.dp)
                        )
                    }
                    Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            val catWithSub = if (!obj.subtype.isNullOrBlank()) "${obj.category.label} · ${obj.subtype}" else obj.category.label
                            Text(
                                text = "${obj.status.glyph} ${obj.status.label} · $catWithSub · Обновлён ${GeoUtils.formatShortDate(obj.updatedAt)}",
                                color = obj.status.color(),
                                fontSize = if (isLandscape) 11.sp else 12.sp,
                                fontWeight = FontWeight.Medium,
                                modifier = Modifier.weight(1f, fill = false)
                            )
                            val detailDbSource = objectSources[obj.id]
                            if (isMultiMounted && detailDbSource != null) {
                                Text(
                                    text = "БД: ${detailDbSource.dbName}",
                                    color = UrbexColors.Amber,
                                    fontFamily = FontFamily.Monospace,
                                    fontSize = 10.sp,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                    modifier = Modifier
                                        .background(UrbexColors.Amber.copy(alpha = 0.14f), RoundedCornerShape(6.dp))
                                        .border(1.dp, UrbexColors.Amber.copy(alpha = 0.35f), RoundedCornerShape(6.dp))
                                        .padding(horizontal = 6.dp, vertical = 2.dp)
                                )
                            }
                        }
                        Text(
                            text = obj.title,
                            color = UrbexColors.TextPrimary,
                            fontSize = if (isLandscape) 18.sp else 22.sp,
                            fontWeight = FontWeight.Bold
                        )
                    }
                }

                if (isLandscape) {
                    // 2-Column Landscape Dossier Top: Media + Telemetry | Status + Map Zone
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                        verticalAlignment = Alignment.Top
                    ) {
                        Column(
                            modifier = Modifier.weight(1.1f),
                            verticalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            if (objPhotos.isNotEmpty()) {
                                val activePhoto = objPhotos[safePhotoIdx]
                                Box(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .height(165.dp)
                                        .clip(RoundedCornerShape(12.dp))
                                        .background(UrbexColors.Surface)
                                        .border(1.dp, UrbexColors.Border, RoundedCornerShape(12.dp))
                                        .urbexBounceClick(0.99f) {
                                            zoomedGallery = ZoomGalleryState(objPhotos, safePhotoIdx, obj.title)
                                        }
                                ) {
                                    AsyncImage(
                                        model = rememberOptimizedImageRequest(activePhoto, 380.dp, 165.dp),
                                        contentDescription = obj.title,
                                        contentScale = ContentScale.Crop,
                                        modifier = Modifier.matchParentSize()
                                    )
                                    if (objPhotos.size > 1) {
                                        Text(
                                            text = "${safePhotoIdx + 1} / ${objPhotos.size}",
                                            color = UrbexColors.TextPrimary,
                                            fontFamily = FontFamily.Monospace,
                                            fontSize = 10.sp,
                                            fontWeight = FontWeight.SemiBold,
                                            modifier = Modifier
                                                .align(Alignment.BottomStart)
                                                .padding(8.dp)
                                                .background(Color(0xCC0D110D), RoundedCornerShape(6.dp))
                                                .border(1.dp, UrbexColors.Border, RoundedCornerShape(6.dp))
                                                .padding(horizontal = 7.dp, vertical = 3.dp)
                                        )
                                    }
                                    Row(
                                        modifier = Modifier
                                            .align(Alignment.BottomEnd)
                                            .padding(8.dp)
                                            .background(Color(0xCC0D110D), RoundedCornerShape(8.dp))
                                            .border(1.dp, UrbexColors.Border, RoundedCornerShape(8.dp))
                                            .padding(horizontal = 8.dp, vertical = 4.dp),
                                        verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.spacedBy(4.dp)
                                    ) {
                                        Icon(Icons.Default.ZoomIn, contentDescription = "Приблизить", tint = UrbexColors.TextPrimary, modifier = Modifier.size(13.dp))
                                        Text("Приблизить", color = UrbexColors.TextPrimary, fontSize = 11.sp)
                                    }
                                }
                                if (objPhotos.size > 1) {
                                    LazyRow(
                                        modifier = Modifier.fillMaxWidth(),
                                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                                    ) {
                                        itemsIndexed(objPhotos) { idx, uri ->
                                            val isSelected = idx == safePhotoIdx
                                            Box(
                                                modifier = Modifier
                                                    .size(width = 56.dp, height = 44.dp)
                                                    .clip(RoundedCornerShape(7.dp))
                                                    .border(
                                                        width = if (isSelected) 2.dp else 1.dp,
                                                        color = if (isSelected) UrbexColors.GreenBright else UrbexColors.Border,
                                                        shape = RoundedCornerShape(7.dp)
                                                    )
                                                    .urbexBounceClick(0.95f) { activePhotoIdx = idx }
                                            ) {
                                                AsyncImage(
                                                    model = rememberOptimizedImageRequest(uri, 56.dp, 44.dp),
                                                    contentDescription = "Фото ${idx + 1}",
                                                    contentScale = ContentScale.Crop,
                                                    modifier = Modifier.matchParentSize()
                                                )
                                            }
                                        }
                                    }
                                }
                            } else {
                                Box(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .height(100.dp)
                                        .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                                        .border(1.dp, UrbexColors.Border, RoundedCornerShape(12.dp)),
                                    contentAlignment = Alignment.Center
                                ) {
                                    Row(
                                        verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                                    ) {
                                        Icon(obj.effectiveIcon().vector(), contentDescription = null, tint = obj.status.color(), modifier = Modifier.size(22.dp))
                                        Text("Локальное фото не добавлено", color = UrbexColors.TextDim, fontSize = 12.sp)
                                    }
                                }
                            }

                            ObjectTelemetryCard(
                                objectId = obj.id,
                                coordsText = GeoUtils.formatDisplayCoordinates(
                                    obj.lat,
                                    obj.lon,
                                    settings.coordinateFormat,
                                    settings.maskCoordinatesOnScreen
                                ),
                                distanceText = GeoUtils.formatDistance(distM),
                                azimuthDeg = azimuth,
                                elevationM = obj.elevationM,
                                authorNodeId = obj.authorNodeId,
                                editorEnabled = settings.editorEnabled,
                                hapticEnabled = settings.hapticFeedback,
                                compact = true,
                                onFocusOnMap = { onFocusOnMap(obj) },
                                onMovePointOnMap = { onMovePointOnMap(obj) }
                            )
                        }

                        Column(
                            modifier = Modifier.weight(1f),
                            verticalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            if (settings.editorEnabled) {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                                ) {
                                    UrbexDropdownField(
                                        selectedValue = obj.status,
                                        label = "Статус достоверности",
                                        compact = true,
                                        options = ReliabilityStatus.entries.map { st ->
                                            UrbexDropdownOption(
                                                value = st,
                                                label = st.label,
                                                accentColor = st.color()
                                            )
                                        },
                                        onSelect = { st ->
                                            val updated = obj.copy(status = st, updatedAt = System.currentTimeMillis())
                                            scope.launch { objectRepository.upsertObject(updated) }
                                        },
                                        modifier = Modifier.weight(1f)
                                    )
                                    UrbexDropdownField<BuildingState?>(
                                        selectedValue = obj.buildingState,
                                        label = "Состояние здания",
                                        placeholder = "Не указано",
                                        compact = true,
                                        options = listOf(
                                            UrbexDropdownOption<BuildingState?>(
                                                value = null,
                                                label = "Не указано"
                                            )
                                        ) + BuildingState.entries.map { bs ->
                                            UrbexDropdownOption<BuildingState?>(
                                                value = bs,
                                                label = bs.label,
                                                accentColor = bs.color()
                                            )
                                        },
                                        onSelect = { bs ->
                                            val updated = obj.copy(buildingState = bs, updatedAt = System.currentTimeMillis())
                                            scope.launch { objectRepository.upsertObject(updated) }
                                        },
                                        modifier = Modifier.weight(1f)
                                    )
                                }
                            } else {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                                ) {
                                    Column(
                                        modifier = Modifier.weight(1f),
                                        verticalArrangement = Arrangement.spacedBy(4.dp)
                                    ) {
                                        Text("Статус достоверности", color = UrbexColors.TextSecondary, fontSize = 11.sp, fontWeight = FontWeight.Medium)
                                        Text(
                                            text = "${obj.status.glyph} ${obj.status.label}",
                                            color = obj.status.color(),
                                            fontSize = 11.sp,
                                            fontWeight = FontWeight.SemiBold,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis,
                                            modifier = Modifier
                                                .fillMaxWidth()
                                                .urbexGlow(obj.status.color(), radius = 10.dp, cornerRadius = 8.dp, alpha = 0.20f)
                                                .background(UrbexColors.Surface, RoundedCornerShape(8.dp))
                                                .border(1.dp, obj.status.color().copy(alpha = 0.6f), RoundedCornerShape(8.dp))
                                                .padding(horizontal = 10.dp, vertical = 8.dp)
                                        )
                                    }
                                    Column(
                                        modifier = Modifier.weight(1f),
                                        verticalArrangement = Arrangement.spacedBy(4.dp)
                                    ) {
                                        Text("Состояние здания", color = UrbexColors.TextSecondary, fontSize = 11.sp, fontWeight = FontWeight.Medium)
                                        val bs = obj.buildingState
                                        val bsColor = bs?.color() ?: UrbexColors.TextDim
                                        Text(
                                            text = bs?.label ?: "Не указано",
                                            color = if (bs != null) bsColor else UrbexColors.TextDim,
                                            fontSize = 11.sp,
                                            fontWeight = FontWeight.SemiBold,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis,
                                            modifier = Modifier
                                                .fillMaxWidth()
                                                .background(UrbexColors.Surface, RoundedCornerShape(8.dp))
                                                .border(1.dp, if (bs != null) bsColor.copy(alpha = 0.55f) else UrbexColors.Border, RoundedCornerShape(8.dp))
                                                .padding(horizontal = 10.dp, vertical = 8.dp)
                                        )
                                    }
                                }
                            }

                            Column(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .urbexCardGlow(
                                        color = UrbexColors.GreenBright,
                                        cornerRadius = 12.dp,
                                        alpha = 0.14f,
                                        radius = 16.dp,
                                        enabled = obj.zone.size >= 3
                                    )
                                    .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                                    .border(1.dp, if (obj.zone.size >= 3) UrbexColors.Green.copy(alpha = 0.45f) else UrbexColors.Border, RoundedCornerShape(12.dp))
                                    .padding(10.dp),
                                verticalArrangement = Arrangement.spacedBy(6.dp)
                            ) {
                                Text("Зона объекта на карте", color = UrbexColors.TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                                if (obj.zone.size >= 3) {
                                    val areaStr = GeoUtils.formatArea(GeoUtils.computePolygonAreaM2(obj.zone))
                                    val perimStr = GeoUtils.formatDistance(GeoUtils.computePolygonPerimeterMeters(obj.zone))
                                    Text(
                                        text = "Точек: ${obj.zone.size} · Площадь: $areaStr · Периметр: $perimStr",
                                        color = UrbexColors.GreenBright,
                                        fontFamily = FontFamily.Monospace,
                                        fontSize = 11.sp
                                    )
                                    val zoneHex = obj.effectiveZoneColor()
                                    val zoneDotColor = remember(zoneHex) {
                                        Color(android.graphics.Color.parseColor(zoneHex))
                                    }
                                    Row(
                                        verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                                    ) {
                                        Box(
                                            modifier = Modifier
                                                .size(10.dp)
                                                .clip(CircleShape)
                                                .background(zoneDotColor)
                                                .border(1.dp, Color.White.copy(alpha = 0.35f), CircleShape)
                                        )
                                        Text(
                                            text = buildString {
                                                append("Стиль: ${obj.zoneStyle.label}")
                                                val effPattern = obj.effectiveZonePattern()
                                                if (effPattern != ZonePattern.NONE) append(" · ${effPattern.label}")
                                                if (obj.zoneColor != null) append(" · $zoneHex")
                                            },
                                            color = UrbexColors.TextSecondary,
                                            fontSize = 11.sp,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis
                                        )
                                    }
                                } else {
                                    Text(
                                        text = "Периметр не размечен.",
                                        color = UrbexColors.TextSecondary,
                                        fontSize = 11.sp
                                    )
                                }
                                if (settings.editorEnabled) {
                                    UrbexOutlineButton(
                                        onClick = { onEditZoneOnMap(obj) },
                                        height = 36.dp,
                                        cornerRadius = 9.dp,
                                        containerColor = UrbexColors.GreenSoft,
                                        borderColor = UrbexColors.Green.copy(alpha = 0.65f),
                                        glowColor = UrbexColors.GreenBright,
                                        glowRadius = 10.dp,
                                        glowAlpha = 0.22f,
                                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 0.dp),
                                        modifier = Modifier.fillMaxWidth()
                                    ) {
                                        Text(
                                            text = if (obj.zone.size >= 3) "Изменить зону на карте" else "Задать зону на карте",
                                            color = UrbexColors.TextPrimary,
                                            fontSize = 11.sp,
                                            fontWeight = FontWeight.SemiBold,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis
                                        )
                                    }
                                }
                            }
                        }
                    }

                    // 2-Column Landscape Dossier Bottom: Notes | Tactical Parameters
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                        verticalAlignment = Alignment.Top
                    ) {
                        Column(
                            modifier = Modifier
                                .weight(1.15f)
                                .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                                .border(1.dp, UrbexColors.Border, RoundedCornerShape(12.dp))
                                .padding(10.dp),
                            verticalArrangement = Arrangement.spacedBy(6.dp)
                        ) {
                            Text("Описание и состояние конструкций", color = UrbexColors.TextSecondary, fontSize = 11.sp, fontWeight = FontWeight.Medium)
                            Text(obj.description, color = UrbexColors.TextPrimary, fontSize = 13.sp, lineHeight = 18.sp)

                            Text("Подход и периметр", color = UrbexColors.TextSecondary, fontSize = 11.sp, fontWeight = FontWeight.Medium)
                            Text(obj.accessNotes, color = UrbexColors.TextSecondary, fontSize = 12.sp, lineHeight = 17.sp)

                            if (obj.hazards.isNotEmpty()) {
                                Text("Факторы риска", color = UrbexColors.Amber, fontSize = 11.sp, fontWeight = FontWeight.Medium)
                                Text(obj.hazards.joinToString(" · "), color = UrbexColors.TextPrimary, fontSize = 12.sp)
                            }
                        }

                        Column(
                            modifier = Modifier
                                .weight(1f)
                                .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                                .border(1.dp, UrbexColors.Border, RoundedCornerShape(12.dp))
                                .padding(10.dp),
                            verticalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Text("Тактические параметры", color = UrbexColors.TextSecondary, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                                Column(modifier = Modifier.weight(1f)) {
                                    Text("Охрана", color = UrbexColors.TextDim, fontSize = 10.sp)
                                    Text(obj.securityLevel.label, color = UrbexColors.TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                                }
                                Column(modifier = Modifier.weight(1f)) {
                                    Text("Сложность доступа", color = UrbexColors.TextDim, fontSize = 10.sp)
                                    Text(obj.entryDifficulty.label, color = UrbexColors.TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                                }
                            }
                            if (!obj.floorsOrDepth.isNullOrBlank()) {
                                Column {
                                    Text("Этажи / глубина", color = UrbexColors.TextDim, fontSize = 10.sp)
                                    Text(obj.floorsOrDepth.orEmpty(), color = UrbexColors.TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                                }
                            }
                            obj.buildingState?.let { bs ->
                                Column {
                                    Text("Состояние здания", color = UrbexColors.TextDim, fontSize = 10.sp)
                                    Text(bs.label, color = bs.color(), fontSize = 12.sp, fontWeight = FontWeight.Medium)
                                }
                            }
                            if (obj.customParams.isNotEmpty()) {
                                Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                    obj.customParams.forEach { p ->
                                        Column(
                                            modifier = Modifier
                                                .fillMaxWidth()
                                                .background(UrbexColors.Background, RoundedCornerShape(8.dp))
                                                .border(1.dp, UrbexColors.Border, RoundedCornerShape(8.dp))
                                                .padding(horizontal = 9.dp, vertical = 7.dp),
                                            verticalArrangement = Arrangement.spacedBy(2.dp)
                                        ) {
                                            Text(
                                                text = p.key,
                                                color = UrbexColors.TextDim,
                                                fontSize = 10.sp,
                                                fontWeight = FontWeight.Medium
                                            )
                                            Text(
                                                text = p.value,
                                                color = UrbexColors.TextPrimary,
                                                fontFamily = FontFamily.Monospace,
                                                fontSize = 11.sp,
                                                lineHeight = 15.sp
                                            )
                                        }
                                    }
                                }
                            }
                        }
                    }
                } else {
                    // Hero Photo Gallery or Placeholder
                    if (objPhotos.isNotEmpty()) {
                        val activePhoto = objPhotos[safePhotoIdx]
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(220.dp)
                                .clip(RoundedCornerShape(12.dp))
                                .background(UrbexColors.Surface)
                                .border(1.dp, UrbexColors.Border, RoundedCornerShape(12.dp))
                                .urbexBounceClick(0.99f) {
                                    zoomedGallery = ZoomGalleryState(objPhotos, safePhotoIdx, obj.title)
                                }
                        ) {
                            AsyncImage(
                                model = rememberOptimizedImageRequest(activePhoto, 420.dp, 220.dp),
                                contentDescription = obj.title,
                                contentScale = ContentScale.Crop,
                                modifier = Modifier.matchParentSize()
                            )
                            if (objPhotos.size > 1) {
                                Text(
                                    text = "${safePhotoIdx + 1} / ${objPhotos.size}",
                                    color = UrbexColors.TextPrimary,
                                    fontFamily = FontFamily.Monospace,
                                    fontSize = 11.sp,
                                    fontWeight = FontWeight.SemiBold,
                                    modifier = Modifier
                                        .align(Alignment.BottomStart)
                                        .padding(10.dp)
                                        .background(Color(0xCC0D110D), RoundedCornerShape(7.dp))
                                        .border(1.dp, UrbexColors.Border, RoundedCornerShape(7.dp))
                                        .padding(horizontal = 8.dp, vertical = 4.dp)
                                )
                            }
                            Row(
                                modifier = Modifier
                                    .align(Alignment.BottomEnd)
                                    .padding(10.dp)
                                    .background(Color(0xCC0D110D), RoundedCornerShape(8.dp))
                                    .border(1.dp, UrbexColors.Border, RoundedCornerShape(8.dp))
                                    .padding(horizontal = 9.dp, vertical = 5.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(5.dp)
                            ) {
                                Icon(Icons.Default.ZoomIn, contentDescription = "Приблизить", tint = UrbexColors.TextPrimary, modifier = Modifier.size(14.dp))
                                Text("Приблизить", color = UrbexColors.TextPrimary, fontSize = 11.sp)
                            }
                        }
                        if (objPhotos.size > 1) {
                            LazyRow(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                itemsIndexed(objPhotos) { idx, uri ->
                                    val isSelected = idx == safePhotoIdx
                                    Box(
                                        modifier = Modifier
                                            .size(width = 68.dp, height = 52.dp)
                                            .clip(RoundedCornerShape(8.dp))
                                            .border(
                                                width = if (isSelected) 2.dp else 1.dp,
                                                color = if (isSelected) UrbexColors.GreenBright else UrbexColors.Border,
                                                shape = RoundedCornerShape(8.dp)
                                            )
                                            .urbexBounceClick(0.95f) { activePhotoIdx = idx }
                                    ) {
                                        AsyncImage(
                                            model = rememberOptimizedImageRequest(uri, 68.dp, 52.dp),
                                            contentDescription = "Фото ${idx + 1}",
                                            contentScale = ContentScale.Crop,
                                            modifier = Modifier.matchParentSize()
                                        )
                                    }
                                }
                            }
                        }
                    } else {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(140.dp)
                                .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                                .border(1.dp, UrbexColors.Border, RoundedCornerShape(12.dp)),
                            contentAlignment = Alignment.Center
                        ) {
                            Column(
                                horizontalAlignment = Alignment.CenterHorizontally,
                                verticalArrangement = Arrangement.spacedBy(6.dp)
                            ) {
                                Icon(obj.effectiveIcon().vector(), contentDescription = null, tint = obj.status.color(), modifier = Modifier.size(30.dp))
                                Text("Локальное фото не добавлено", color = UrbexColors.TextDim, fontSize = 12.sp)
                            }
                        }
                    }

                    // Telemetry Grid Card
                    ObjectTelemetryCard(
                        objectId = obj.id,
                        coordsText = GeoUtils.formatDisplayCoordinates(
                            obj.lat,
                            obj.lon,
                            settings.coordinateFormat,
                            settings.maskCoordinatesOnScreen
                        ),
                        distanceText = GeoUtils.formatDistance(distM),
                        azimuthDeg = azimuth,
                        elevationM = obj.elevationM,
                        authorNodeId = obj.authorNodeId,
                        editorEnabled = settings.editorEnabled,
                        hapticEnabled = settings.hapticFeedback,
                        compact = false,
                        onFocusOnMap = { onFocusOnMap(obj) },
                        onMovePointOnMap = { onMovePointOnMap(obj) }
                    )

                    // Reliability Status & Building State Selectors
                    if (settings.editorEnabled) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            UrbexDropdownField(
                                selectedValue = obj.status,
                                label = "Статус достоверности",
                                options = ReliabilityStatus.entries.map { st ->
                                    UrbexDropdownOption(
                                        value = st,
                                        label = st.label,
                                        accentColor = st.color()
                                    )
                                },
                                onSelect = { st ->
                                    val updated = obj.copy(status = st, updatedAt = System.currentTimeMillis())
                                    scope.launch { objectRepository.upsertObject(updated) }
                                },
                                modifier = Modifier.weight(1f)
                            )
                            UrbexDropdownField<BuildingState?>(
                                selectedValue = obj.buildingState,
                                label = "Состояние здания",
                                placeholder = "Не указано",
                                options = listOf(
                                    UrbexDropdownOption<BuildingState?>(
                                        value = null,
                                        label = "Не указано"
                                    )
                                ) + BuildingState.entries.map { bs ->
                                    UrbexDropdownOption<BuildingState?>(
                                        value = bs,
                                        label = bs.label,
                                        accentColor = bs.color()
                                    )
                                },
                                onSelect = { bs ->
                                    val updated = obj.copy(buildingState = bs, updatedAt = System.currentTimeMillis())
                                    scope.launch { objectRepository.upsertObject(updated) }
                                },
                                modifier = Modifier.weight(1f)
                            )
                        }
                    } else {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Column(
                                modifier = Modifier.weight(1f),
                                verticalArrangement = Arrangement.spacedBy(4.dp)
                            ) {
                                Text("Статус достоверности", color = UrbexColors.TextSecondary, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                                Text(
                                    text = "${obj.status.glyph} ${obj.status.label}",
                                    color = obj.status.color(),
                                    fontSize = 12.sp,
                                    fontWeight = FontWeight.SemiBold,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .urbexGlow(obj.status.color(), radius = 10.dp, cornerRadius = 8.dp, alpha = 0.20f)
                                        .background(UrbexColors.Surface, RoundedCornerShape(8.dp))
                                        .border(1.dp, obj.status.color().copy(alpha = 0.6f), RoundedCornerShape(8.dp))
                                        .padding(horizontal = 10.dp, vertical = 10.dp)
                                )
                            }
                            Column(
                                modifier = Modifier.weight(1f),
                                verticalArrangement = Arrangement.spacedBy(4.dp)
                            ) {
                                Text("Состояние здания", color = UrbexColors.TextSecondary, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                                val bs = obj.buildingState
                                val bsColor = bs?.color() ?: UrbexColors.TextDim
                                Text(
                                    text = bs?.label ?: "Не указано",
                                    color = if (bs != null) bsColor else UrbexColors.TextDim,
                                    fontSize = 12.sp,
                                    fontWeight = FontWeight.SemiBold,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .background(UrbexColors.Surface, RoundedCornerShape(8.dp))
                                        .border(1.dp, if (bs != null) bsColor.copy(alpha = 0.55f) else UrbexColors.Border, RoundedCornerShape(8.dp))
                                        .padding(horizontal = 10.dp, vertical = 10.dp)
                                )
                            }
                        }
                    }

                    Text("Описание и состояние конструкций", color = UrbexColors.TextSecondary, fontSize = 12.sp)
                    Text(obj.description, color = UrbexColors.TextPrimary, fontSize = 14.sp, lineHeight = 20.sp)

                    Text("Подход и периметр", color = UrbexColors.TextSecondary, fontSize = 12.sp)
                    Text(obj.accessNotes, color = UrbexColors.TextSecondary, fontSize = 13.sp, lineHeight = 19.sp)

                    if (obj.hazards.isNotEmpty()) {
                        Text("Факторы риска", color = UrbexColors.Amber, fontSize = 12.sp)
                        Text(obj.hazards.joinToString(" · "), color = UrbexColors.TextPrimary, fontSize = 13.sp)
                    }

                    // Tactical Parameters Card
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                            .border(1.dp, UrbexColors.Border, RoundedCornerShape(12.dp))
                            .padding(14.dp),
                        verticalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        Text("Тактические параметры", color = UrbexColors.TextSecondary, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
                        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text("Охрана", color = UrbexColors.TextDim, fontSize = 11.sp)
                                Text(obj.securityLevel.label, color = UrbexColors.TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                            }
                            Column(modifier = Modifier.weight(1f)) {
                                Text("Сложность доступа", color = UrbexColors.TextDim, fontSize = 11.sp)
                                Text(obj.entryDifficulty.label, color = UrbexColors.TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                            }
                        }
                        if (!obj.floorsOrDepth.isNullOrBlank()) {
                            Column {
                                Text("Этажи / глубина", color = UrbexColors.TextDim, fontSize = 11.sp)
                                Text(obj.floorsOrDepth.orEmpty(), color = UrbexColors.TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                            }
                        }
                        obj.buildingState?.let { bs ->
                            Column {
                                Text("Состояние здания", color = UrbexColors.TextDim, fontSize = 11.sp)
                                Text(bs.label, color = bs.color(), fontSize = 12.sp, fontWeight = FontWeight.Medium)
                            }
                        }
                        if (obj.customParams.isNotEmpty()) {
                            Column(verticalArrangement = Arrangement.spacedBy(7.dp)) {
                                obj.customParams.forEach { p ->
                                    Column(
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .background(UrbexColors.Background, RoundedCornerShape(8.dp))
                                            .border(1.dp, UrbexColors.Border, RoundedCornerShape(8.dp))
                                            .padding(horizontal = 10.dp, vertical = 8.dp),
                                        verticalArrangement = Arrangement.spacedBy(3.dp)
                                    ) {
                                        Text(
                                            text = p.key,
                                            color = UrbexColors.TextDim,
                                            fontSize = 11.sp,
                                            fontWeight = FontWeight.Medium
                                        )
                                        Text(
                                            text = p.value,
                                            color = UrbexColors.TextPrimary,
                                            fontFamily = FontFamily.Monospace,
                                            fontSize = 12.sp,
                                            lineHeight = 17.sp
                                        )
                                    }
                                }
                            }
                        }
                    }

                    // Map Zone Card
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .urbexCardGlow(
                                color = UrbexColors.GreenBright,
                                cornerRadius = 12.dp,
                                alpha = 0.14f,
                                radius = 16.dp,
                                enabled = obj.zone.size >= 3
                            )
                            .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                            .border(1.dp, if (obj.zone.size >= 3) UrbexColors.Green.copy(alpha = 0.45f) else UrbexColors.Border, RoundedCornerShape(12.dp))
                            .padding(14.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Text("Зона объекта на карте", color = UrbexColors.TextPrimary, fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                        if (obj.zone.size >= 3) {
                            val areaStr = GeoUtils.formatArea(GeoUtils.computePolygonAreaM2(obj.zone))
                            val perimStr = GeoUtils.formatDistance(GeoUtils.computePolygonPerimeterMeters(obj.zone))
                            Text(
                                text = "Точек: ${obj.zone.size} · Площадь: $areaStr · Периметр: $perimStr",
                                color = UrbexColors.GreenBright,
                                fontFamily = FontFamily.Monospace,
                                fontSize = 12.sp
                            )
                            val zoneHex = obj.effectiveZoneColor()
                            val zoneDotColor = remember(zoneHex) {
                                Color(android.graphics.Color.parseColor(zoneHex))
                            }
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(7.dp)
                            ) {
                                Box(
                                    modifier = Modifier
                                        .size(11.dp)
                                        .clip(CircleShape)
                                        .background(zoneDotColor)
                                        .border(1.dp, Color.White.copy(alpha = 0.35f), CircleShape)
                                )
                                Text(
                                    text = buildString {
                                        append("Стиль: ${obj.zoneStyle.label}")
                                        val effPattern = obj.effectiveZonePattern()
                                        if (effPattern != ZonePattern.NONE) append(" · ${effPattern.label}")
                                        if (obj.zoneColor != null) append(" · $zoneHex")
                                    },
                                    color = UrbexColors.TextSecondary,
                                    fontSize = 12.sp
                                )
                            }
                        } else {
                            Text(
                                text = "Периметр не размечен.",
                                color = UrbexColors.TextSecondary,
                                fontSize = 12.sp
                            )
                        }
                        if (settings.editorEnabled) {
                            UrbexOutlineButton(
                                onClick = { onEditZoneOnMap(obj) },
                                height = 40.dp,
                                cornerRadius = 9.dp,
                                containerColor = UrbexColors.GreenSoft,
                                borderColor = UrbexColors.Green.copy(alpha = 0.65f),
                                glowColor = UrbexColors.GreenBright,
                                glowRadius = 10.dp,
                                glowAlpha = 0.22f,
                                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 0.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                Text(
                                    text = if (obj.zone.size >= 3) "Изменить зону на карте" else "Задать зону на карте",
                                    color = UrbexColors.TextPrimary,
                                    fontSize = 12.sp,
                                    fontWeight = FontWeight.SemiBold,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                                )
                            }
                        }
                    }
                }
            }
        } else {
            // Objects Browser with unified Toolbar Card + 3 View Modes + Pagination
            val outerH = if (isLandscape) 10.dp else 12.dp
            val innerH = if (isLandscape) 8.dp else 12.dp
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .background(UrbexColors.Background)
                    .padding(top = if (isLandscape) 8.dp else 12.dp),
                verticalArrangement = Arrangement.spacedBy(if (isLandscape) 4.dp else 4.dp)
            ) {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = outerH)
                        .urbexTileEnter(0, offsetDp = 8.dp)
                        .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                        .border(1.dp, UrbexColors.Border, RoundedCornerShape(12.dp))
                        .padding(top = 8.dp, bottom = 5.dp),
                    verticalArrangement = Arrangement.spacedBy(if (isLandscape) 4.dp else 5.dp)
                ) {
                    if (isLandscape) {
                        // Compact 2-row Landscape Toolbar
                        Row(
                            modifier = Modifier.fillMaxWidth().padding(horizontal = innerH),
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            UrbexCompactInputField(
                                value = query,
                                onValueChange = { query = it },
                                placeholder = "Поиск по объектам...",
                                leadingIcon = Icons.Default.Search,
                                showClearButton = true,
                                minHeight = 36.dp,
                                modifier = Modifier.weight(1f)
                            )

                            Row(
                                modifier = Modifier
                                    .width(235.dp)
                                    .background(UrbexColors.Background, RoundedCornerShape(8.dp))
                                    .border(1.dp, UrbexColors.Border, RoundedCornerShape(8.dp))
                                    .padding(2.dp),
                                horizontalArrangement = Arrangement.spacedBy(2.dp)
                            ) {
                                ObjectsViewMode.entries.forEach { mode ->
                                    val active = viewMode == mode
                                    Text(
                                        text = mode.label,
                                        color = if (active) UrbexColors.TextPrimary else UrbexColors.TextSecondary,
                                        fontSize = 10.sp,
                                        fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                                        textAlign = TextAlign.Center,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                        modifier = Modifier
                                            .weight(1f)
                                            .urbexGlow(UrbexColors.GreenBright, radius = 8.dp, cornerRadius = 6.dp, alpha = 0.16f, enabled = active)
                                            .background(if (active) UrbexColors.Elevated else Color.Transparent, RoundedCornerShape(6.dp))
                                            .urbexBounceClick(0.96f) { setViewModeOverride(mode) }
                                            .padding(horizontal = 4.dp, vertical = 6.dp)
                                    )
                                }
                            }
                        }

                        Row(
                            modifier = Modifier.fillMaxWidth().padding(end = innerH),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            LazyRow(
                                modifier = Modifier.weight(1f),
                                contentPadding = PaddingValues(start = innerH, end = 6.dp, top = 4.dp, bottom = 4.dp),
                                horizontalArrangement = Arrangement.spacedBy(6.dp)
                            ) {
                                item(key = "all") {
                                    FilterChipButton(
                                        label = "Все",
                                        selected = statusFilter == null,
                                        compact = true,
                                        onClick = { setStatusFilter(null) }
                                    )
                                }
                                items(ReliabilityStatus.entries, key = { it.name }) { status ->
                                    FilterChipButton(
                                        label = "${status.glyph} ${status.label}",
                                        selected = statusFilter == status,
                                        compact = true,
                                        onClick = { setStatusFilter(status) }
                                    )
                                }
                            }
                            Text(
                                text = "${objects.size}",
                                color = UrbexColors.TextSecondary,
                                fontFamily = FontFamily.Monospace,
                                fontSize = 11.sp,
                                modifier = Modifier
                                    .background(UrbexColors.Background, RoundedCornerShape(6.dp))
                                    .border(1.dp, UrbexColors.Border, RoundedCornerShape(6.dp))
                                    .padding(horizontal = 7.dp, vertical = 4.dp)
                            )
                        }
                    } else {
                        // Compact 3-row Portrait Toolbar (Search, View Switcher + Count, Full-width Filter Chips)
                        UrbexCompactInputField(
                            value = query,
                            onValueChange = { query = it },
                            placeholder = "Поиск по названию, подходу...",
                            leadingIcon = Icons.Default.Search,
                            showClearButton = true,
                            minHeight = 36.dp,
                            modifier = Modifier.fillMaxWidth().padding(horizontal = innerH)
                        )

                        Row(
                            modifier = Modifier.fillMaxWidth().padding(horizontal = innerH),
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Row(
                                modifier = Modifier
                                    .weight(1f)
                                    .background(UrbexColors.Background, RoundedCornerShape(8.dp))
                                    .border(1.dp, UrbexColors.Border, RoundedCornerShape(8.dp))
                                    .padding(2.dp),
                                horizontalArrangement = Arrangement.spacedBy(2.dp)
                            ) {
                                ObjectsViewMode.entries.forEach { mode ->
                                    val active = viewMode == mode
                                    Text(
                                        text = mode.label,
                                        color = if (active) UrbexColors.TextPrimary else UrbexColors.TextSecondary,
                                        fontSize = 11.sp,
                                        fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                                        textAlign = TextAlign.Center,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                        modifier = Modifier
                                            .weight(1f)
                                            .urbexGlow(UrbexColors.GreenBright, radius = 8.dp, cornerRadius = 6.dp, alpha = 0.16f, enabled = active)
                                            .background(if (active) UrbexColors.Elevated else Color.Transparent, RoundedCornerShape(6.dp))
                                            .urbexBounceClick(0.96f) { setViewModeOverride(mode) }
                                            .padding(horizontal = 6.dp, vertical = 5.dp)
                                    )
                                }
                            }

                            Text(
                                text = "${objects.size}",
                                color = UrbexColors.TextSecondary,
                                fontFamily = FontFamily.Monospace,
                                fontSize = 11.sp,
                                modifier = Modifier
                                    .background(UrbexColors.Background, RoundedCornerShape(7.dp))
                                    .border(1.dp, UrbexColors.Border, RoundedCornerShape(7.dp))
                                    .padding(horizontal = 8.dp, vertical = 5.dp)
                            )
                        }

                        LazyRow(
                            modifier = Modifier.fillMaxWidth(),
                            contentPadding = PaddingValues(horizontal = innerH, vertical = 2.dp),
                            horizontalArrangement = Arrangement.spacedBy(6.dp)
                        ) {
                            item(key = "all") {
                                FilterChipButton(
                                    label = "Все",
                                    selected = statusFilter == null,
                                    compact = true,
                                    onClick = { setStatusFilter(null) }
                                )
                            }
                            items(ReliabilityStatus.entries, key = { it.name }) { status ->
                                FilterChipButton(
                                    label = "${status.glyph} ${status.label}",
                                    selected = statusFilter == status,
                                    compact = true,
                                    onClick = { setStatusFilter(status) }
                                )
                            }
                        }
                    }
                }

                AnimatedContent(
                    targetState = Pair(viewMode, paginated.isEmpty()),
                    transitionSpec = { fadeIn(tween(150)) togetherWith fadeOut(tween(90)) },
                    label = "ObjectsViewModeTransition"
                ) { (mode, isEmpty) ->
                    if (isEmpty) {
                        Box(
                            modifier = Modifier.fillMaxSize().padding(bottom = bottomContentPadding),
                            contentAlignment = Alignment.Center
                        ) {
                            Text(
                                text = "Объекты по заданному фильтру не найдены.",
                                color = UrbexColors.TextSecondary,
                                fontSize = 13.sp
                            )
                        }
                    } else when (mode) {
                        ObjectsViewMode.LIST -> {
                            LazyVerticalGrid(
                                state = listGridState,
                                columns = GridCells.Fixed(if (isLandscape) 2 else 1),
                                modifier = Modifier.fillMaxSize(),
                                contentPadding = PaddingValues(start = outerH, end = outerH, top = 6.dp, bottom = (if (isLandscape) 12.dp else 24.dp) + bottomContentPadding),
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                                verticalArrangement = Arrangement.spacedBy(6.dp)
                            ) {
                                itemsIndexed(paginated, key = { _, it -> it.id }) { idx, item ->
                                    val distLabel = remember(currentFix.lat, currentFix.lon, item.lat, item.lon) {
                                        GeoUtils.formatDistance(
                                            GeoUtils.haversineDistanceMeters(currentFix.lat, currentFix.lon, item.lat, item.lon)
                                        )
                                    }
                                    val coordsLabel = remember(
                                        item.lat,
                                        item.lon,
                                        settings.coordinateFormat,
                                        settings.maskCoordinatesOnScreen
                                    ) {
                                        GeoUtils.formatDisplayCoordinates(
                                            item.lat,
                                            item.lon,
                                            settings.coordinateFormat,
                                            settings.maskCoordinatesOnScreen
                                        )
                                    }
                                    val itemPhotos = remember(item.id, item.photoUri, item.photos) { item.allPhotos() }
                                    val borderColor = if (item.status == ReliabilityStatus.HAZARDOUS) item.status.color().copy(alpha = 0.45f) else UrbexColors.Border
                                    Row(
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .animateItem()
                                            .urbexTileEnter(idx + 1)
                                            .urbexCardGlow(
                                                color = item.status.color(),
                                                cornerRadius = 10.dp,
                                                alpha = 0.14f,
                                                radius = 12.dp,
                                                enabled = item.status == ReliabilityStatus.HAZARDOUS
                                            )
                                            .background(UrbexColors.Surface, RoundedCornerShape(10.dp))
                                            .border(1.dp, borderColor, RoundedCornerShape(10.dp))
                                            .urbexBounceClick(0.98f) {
                                                setActiveObject(item.id)
                                            }
                                            .padding(horizontal = if (isLandscape) 8.dp else 10.dp, vertical = if (isLandscape) 7.dp else 10.dp),
                                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                                        verticalAlignment = Alignment.CenterVertically
                                    ) {
                                        ObjectThumbnail(
                                            photoUri = itemPhotos.firstOrNull(),
                                            photoCount = itemPhotos.size,
                                            title = item.title,
                                            icon = item.effectiveIcon(),
                                            accentColor = item.status.color(),
                                            size = if (isLandscape) 40.dp else 48.dp
                                        )
                                        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                            Text(item.title, color = UrbexColors.TextPrimary, fontSize = 13.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                            CopyableCoordinatesChip(
                                                displayText = coordsLabel,
                                                copyText = coordsLabel,
                                                hapticEnabled = settings.hapticFeedback,
                                                onClick = { onFocusOnMap(item) }
                                            )
                                        }
                                        Column(horizontalAlignment = Alignment.End, verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                            Text("${item.status.glyph} ${item.status.label}", color = item.status.color(), fontSize = 10.sp)
                                            Text(distLabel, color = UrbexColors.TextPrimary, fontFamily = FontFamily.Monospace, fontSize = 11.sp)
                                        }
                                    }
                                }
                                if (objects.size > paginated.size) {
                                    item(
                                        key = "load-more-list",
                                        span = { GridItemSpan(maxLineSpan) }
                                    ) {
                                        LoadMoreButton(remaining = objects.size - paginated.size) {
                                            visibleLimit += settings.pageSize.coerceAtLeast(8)
                                        }
                                    }
                                }
                            }
                        }

                        ObjectsViewMode.COMPACT -> {
                            LazyVerticalGrid(
                                state = compactGridState,
                                columns = GridCells.Fixed(if (isLandscape) 2 else 1),
                                modifier = Modifier.fillMaxSize(),
                                contentPadding = PaddingValues(start = outerH, end = outerH, top = 6.dp, bottom = (if (isLandscape) 12.dp else 24.dp) + bottomContentPadding),
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                                verticalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                itemsIndexed(paginated, key = { _, it -> it.id }) { idx, item ->
                                    val distLabel = remember(currentFix.lat, currentFix.lon, item.lat, item.lon) {
                                        GeoUtils.formatDistance(
                                            GeoUtils.haversineDistanceMeters(currentFix.lat, currentFix.lon, item.lat, item.lon)
                                        )
                                    }
                                    val coordsLabel = remember(
                                        item.lat,
                                        item.lon,
                                        settings.coordinateFormat,
                                        settings.maskCoordinatesOnScreen
                                    ) {
                                        GeoUtils.formatDisplayCoordinates(
                                            item.lat,
                                            item.lon,
                                            settings.coordinateFormat,
                                            settings.maskCoordinatesOnScreen
                                        )
                                    }
                                    val itemPhotos = remember(item.id, item.photoUri, item.photos) { item.allPhotos() }
                                    val borderColor = if (item.status == ReliabilityStatus.HAZARDOUS) item.status.color().copy(alpha = 0.45f) else UrbexColors.Border
                                    Row(
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .animateItem()
                                            .urbexTileEnter(idx + 1)
                                            .urbexCardGlow(
                                                color = item.status.color(),
                                                cornerRadius = 12.dp,
                                                alpha = 0.14f,
                                                radius = 12.dp,
                                                enabled = item.status == ReliabilityStatus.HAZARDOUS
                                            )
                                            .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                                            .border(1.dp, borderColor, RoundedCornerShape(12.dp))
                                            .urbexBounceClick(0.98f) {
                                                setActiveObject(item.id)
                                            }
                                            .padding(if (isLandscape) 9.dp else 12.dp),
                                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                                        verticalAlignment = Alignment.CenterVertically
                                    ) {
                                        ObjectThumbnail(
                                            photoUri = itemPhotos.firstOrNull(),
                                            photoCount = itemPhotos.size,
                                            title = item.title,
                                            icon = item.effectiveIcon(),
                                            accentColor = item.status.color(),
                                            size = if (isLandscape) 52.dp else 68.dp
                                        )
                                        Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                                Text("${item.status.glyph} ${item.status.label}", color = item.status.color(), fontSize = 11.sp)
                                                Text(distLabel, color = UrbexColors.TextPrimary, fontFamily = FontFamily.Monospace, fontSize = 11.sp)
                                            }
                                            Text(item.title, color = UrbexColors.TextPrimary, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                            Text(item.description, color = UrbexColors.TextSecondary, fontSize = 11.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                            val itemCatSub = if (!item.subtype.isNullOrBlank()) "${item.category.label} · ${item.subtype}" else item.category.label
                                            CopyableCoordinatesChip(
                                                displayText = "$coordsLabel · $itemCatSub",
                                                copyText = coordsLabel,
                                                hapticEnabled = settings.hapticFeedback,
                                                onClick = { onFocusOnMap(item) }
                                            )
                                        }
                                    }
                                }
                                if (objects.size > paginated.size) {
                                    item(
                                        key = "load-more-compact",
                                        span = { GridItemSpan(maxLineSpan) }
                                    ) {
                                        LoadMoreButton(remaining = objects.size - paginated.size) {
                                            visibleLimit += settings.pageSize.coerceAtLeast(8)
                                        }
                                    }
                                }
                            }
                        }

                        ObjectsViewMode.CARDS -> {
                            LazyVerticalGrid(
                                state = cardsGridState,
                                columns = GridCells.Adaptive(minSize = if (isLandscape) 225.dp else 260.dp),
                                modifier = Modifier.fillMaxSize(),
                                contentPadding = PaddingValues(start = outerH, end = outerH, top = 6.dp, bottom = (if (isLandscape) 12.dp else 24.dp) + bottomContentPadding),
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                                verticalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                itemsIndexed(paginated, key = { _, it -> it.id }) { idx, item ->
                                    val distLabel = remember(currentFix.lat, currentFix.lon, item.lat, item.lon) {
                                        GeoUtils.formatDistance(
                                            GeoUtils.haversineDistanceMeters(currentFix.lat, currentFix.lon, item.lat, item.lon)
                                        )
                                    }
                                    val coordsLabel = remember(
                                        item.lat,
                                        item.lon,
                                        settings.coordinateFormat,
                                        settings.maskCoordinatesOnScreen
                                    ) {
                                        GeoUtils.formatDisplayCoordinates(
                                            item.lat,
                                            item.lon,
                                            settings.coordinateFormat,
                                            settings.maskCoordinatesOnScreen
                                        )
                                    }
                                    val cardSource = objectSources[item.id]
                                    val itemPhotos = remember(item.id, item.photoUri, item.photos) { item.allPhotos() }
                                    val coverPhoto = itemPhotos.firstOrNull()
                                    val coverHeight = if (isLandscape) 96.dp else 130.dp
                                    val borderColor = if (item.status == ReliabilityStatus.HAZARDOUS) item.status.color().copy(alpha = 0.45f) else UrbexColors.Border
                                    Column(
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .animateItem()
                                            .urbexTileEnter(idx + 1)
                                            .urbexCardGlow(
                                                color = item.status.color(),
                                                cornerRadius = 12.dp,
                                                alpha = 0.14f,
                                                radius = 12.dp,
                                                enabled = item.status == ReliabilityStatus.HAZARDOUS
                                            )
                                            .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
                                            .border(1.dp, borderColor, RoundedCornerShape(12.dp))
                                            .clip(RoundedCornerShape(12.dp))
                                            .urbexBounceClick(0.97f) {
                                                setActiveObject(item.id)
                                            }
                                    ) {
                                        if (coverPhoto != null) {
                                            Box(
                                                modifier = Modifier
                                                    .fillMaxWidth()
                                                    .height(coverHeight)
                                                    .background(UrbexColors.Background)
                                            ) {
                                                AsyncImage(
                                                    model = rememberOptimizedImageRequest(coverPhoto, 340.dp, coverHeight),
                                                    contentDescription = item.title,
                                                    contentScale = ContentScale.Crop,
                                                    modifier = Modifier.matchParentSize()
                                                )
                                                if (itemPhotos.size > 1) {
                                                    Text(
                                                        text = "${itemPhotos.size} фото",
                                                        color = UrbexColors.TextPrimary,
                                                        fontFamily = FontFamily.Monospace,
                                                        fontSize = 10.sp,
                                                        fontWeight = FontWeight.SemiBold,
                                                        modifier = Modifier
                                                            .align(Alignment.BottomStart)
                                                            .padding(6.dp)
                                                            .background(Color(0xCC0D110D), RoundedCornerShape(6.dp))
                                                            .border(1.dp, UrbexColors.Border, RoundedCornerShape(6.dp))
                                                            .padding(horizontal = 6.dp, vertical = 2.dp)
                                                    )
                                                }
                                                Row(
                                                    modifier = Modifier
                                                        .align(Alignment.TopEnd)
                                                        .padding(6.dp)
                                                        .background(Color(0xCC0D110D), RoundedCornerShape(7.dp))
                                                        .border(1.dp, UrbexColors.Border, RoundedCornerShape(7.dp))
                                                        .urbexBounceClick(0.9f) {
                                                            zoomedGallery = ZoomGalleryState(itemPhotos, 0, item.title)
                                                        }
                                                        .padding(horizontal = 7.dp, vertical = 4.dp),
                                                    verticalAlignment = Alignment.CenterVertically,
                                                    horizontalArrangement = Arrangement.spacedBy(3.dp)
                                                ) {
                                                    Icon(Icons.Default.ZoomIn, contentDescription = "Приблизить фото", tint = UrbexColors.TextPrimary, modifier = Modifier.size(13.dp))
                                                }
                                            }
                                        }
                                        Column(modifier = Modifier.padding(if (isLandscape) 9.dp else 12.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                                            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                                                Text("${item.status.glyph} ${item.status.label}", color = item.status.color(), fontSize = 11.sp)
                                                Text(
                                                    text = if (!item.subtype.isNullOrBlank()) "${item.category.label} · ${item.subtype}" else item.category.label,
                                                    color = UrbexColors.TextSecondary,
                                                    fontSize = 11.sp,
                                                    maxLines = 1,
                                                    overflow = TextOverflow.Ellipsis,
                                                    modifier = Modifier.weight(1f, fill = false).padding(start = 6.dp)
                                                )
                                            }
                                            if (isMultiMounted && cardSource != null) {
                                                Text(
                                                    text = cardSource.dbName,
                                                    color = UrbexColors.Amber,
                                                    fontFamily = FontFamily.Monospace,
                                                    fontSize = 9.sp,
                                                    maxLines = 1,
                                                    overflow = TextOverflow.Ellipsis,
                                                    modifier = Modifier
                                                        .background(UrbexColors.Amber.copy(alpha = 0.14f), RoundedCornerShape(4.dp))
                                                        .padding(horizontal = 5.dp, vertical = 1.dp)
                                                )
                                            }
                                            Row(
                                                verticalAlignment = Alignment.CenterVertically,
                                                horizontalArrangement = Arrangement.spacedBy(6.dp)
                                            ) {
                                                Icon(
                                                    imageVector = item.effectiveIcon().vector(),
                                                    contentDescription = null,
                                                    tint = item.status.color(),
                                                    modifier = Modifier.size(15.dp)
                                                )
                                                Text(item.title, color = UrbexColors.TextPrimary, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                            }
                                            item.buildingState?.let { bs ->
                                                Row(
                                                    verticalAlignment = Alignment.CenterVertically,
                                                    horizontalArrangement = Arrangement.spacedBy(5.dp)
                                                ) {
                                                    Box(
                                                        modifier = Modifier
                                                            .size(6.dp)
                                                            .clip(CircleShape)
                                                            .background(bs.color())
                                                    )
                                                    Text(
                                                        text = bs.label,
                                                        color = bs.color(),
                                                        fontSize = 10.sp,
                                                        fontWeight = FontWeight.Medium,
                                                        maxLines = 1,
                                                        overflow = TextOverflow.Ellipsis
                                                    )
                                                }
                                            }
                                            Text(item.description, color = UrbexColors.TextSecondary, fontSize = 11.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
                                            Row(
                                                modifier = Modifier.fillMaxWidth().padding(top = 3.dp),
                                                horizontalArrangement = Arrangement.SpaceBetween,
                                                verticalAlignment = Alignment.CenterVertically
                                            ) {
                                                CopyableCoordinatesChip(
                                                    displayText = coordsLabel,
                                                    copyText = coordsLabel,
                                                    hapticEnabled = settings.hapticFeedback,
                                                    modifier = Modifier.weight(1f),
                                                    onClick = { onFocusOnMap(item) }
                                                )
                                                Text(distLabel, color = UrbexColors.TextPrimary, fontFamily = FontFamily.Monospace, fontSize = 11.sp)
                                            }
                                        }
                                    }
                                }
                                if (objects.size > paginated.size) {
                                    item(
                                        key = "load-more-cards",
                                        span = { GridItemSpan(maxLineSpan) }
                                    ) {
                                        LoadMoreButton(remaining = objects.size - paginated.size) {
                                            visibleLimit += settings.pageSize.coerceAtLeast(8)
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    if (settings.editorEnabled && (showCreateDialog || editingTarget != null || resumedDraftState != null)) {
        ObjectEditorDialog(
            initialLat = currentFix.lat,
            initialLon = currentFix.lon,
            initialElevationM = currentFix.altitudeM ?: 140,
            defaultZoneRadiusM = settings.defaultZoneRadiusM,
            authorNodeId = profile.nodeId,
            editingObject = editingTarget,
            initialDraft = resumedDraftState,
            onDismiss = {
                showCreateDialog = false
                editingTarget = null
                resumedDraftState = null
            },
            onSave = { savedObj ->
                scope.launch {
                    objectRepository.upsertObject(savedObj)
                    setActiveObject(savedObj.id)
                    showCreateDialog = false
                    editingTarget = null
                    resumedDraftState = null
                }
            },
            onOpenZoneEditor = { savedObj ->
                scope.launch {
                    objectRepository.upsertObject(savedObj)
                    setActiveObject(savedObj.id)
                    showCreateDialog = false
                    editingTarget = null
                    resumedDraftState = null
                    onEditZoneOnMap(savedObj)
                }
            },
            onOpenPointMover = { draft ->
                showCreateDialog = false
                editingTarget = null
                resumedDraftState = null
                onMovePointFromEditor(draft)
            }
        )
    }

    zoomedGallery?.let { gallery ->
        val safeIdx = gallery.initialIndex.coerceIn(0, (gallery.photos.size - 1).coerceAtLeast(0))
        PhotoZoomDialog(
            photoUri = gallery.photos[safeIdx],
            photos = gallery.photos,
            initialIndex = safeIdx,
            title = gallery.title,
            onDismiss = { zoomedGallery = null }
        )
    }
}

@Composable
private fun rememberOptimizedImageRequest(
    uri: String,
    widthDp: Dp,
    heightDp: Dp
): ImageRequest {
    val context = LocalContext.current
    val density = LocalDensity.current
    val widthPx = with(density) { widthDp.roundToPx().coerceAtLeast(1) }
    val heightPx = with(density) { heightDp.roundToPx().coerceAtLeast(1) }
    return remember(context, uri, widthPx, heightPx) {
        ImageRequest.Builder(context)
            .data(uri)
            .size(widthPx, heightPx)
            .crossfade(false)
            .build()
    }
}

@Composable
private fun ObjectThumbnail(
    photoUri: String?,
    photoCount: Int = if (photoUri != null) 1 else 0,
    title: String,
    icon: ObjectIcon = ObjectIcon.PIN,
    accentColor: Color = UrbexColors.GreenBright,
    size: Dp
) {
    if (photoUri != null) {
        Box(
            modifier = Modifier
                .size(size)
                .clip(RoundedCornerShape(8.dp))
                .background(UrbexColors.Background)
                .border(1.dp, UrbexColors.Border, RoundedCornerShape(8.dp))
        ) {
            AsyncImage(
                model = rememberOptimizedImageRequest(photoUri, size, size),
                contentDescription = title,
                contentScale = ContentScale.Crop,
                modifier = Modifier.matchParentSize()
            )
            if (photoCount > 1) {
                Text(
                    text = "$photoCount",
                    color = UrbexColors.TextPrimary,
                    fontFamily = FontFamily.Monospace,
                    fontSize = 9.sp,
                    fontWeight = FontWeight.Bold,
                    modifier = Modifier
                        .align(Alignment.BottomEnd)
                        .padding(3.dp)
                        .background(Color(0xCC0D110D), RoundedCornerShape(4.dp))
                        .padding(horizontal = 4.dp, vertical = 1.dp)
                )
            }
        }
    } else {
        Box(
            modifier = Modifier
                .size(size)
                .background(UrbexColors.Background, RoundedCornerShape(8.dp))
                .border(1.dp, accentColor.copy(alpha = 0.4f), RoundedCornerShape(8.dp)),
            contentAlignment = Alignment.Center
        ) {
            Icon(icon.vector(), contentDescription = icon.label, tint = accentColor, modifier = Modifier.size(20.dp))
        }
    }
}

@Composable
private fun LoadMoreButton(remaining: Int, onClick: () -> Unit) {
    UrbexOutlineButton(
        onClick = onClick,
        height = 38.dp,
        cornerRadius = 9.dp,
        borderColor = UrbexColors.BorderStrong,
        glowColor = null,
        contentPadding = PaddingValues(horizontal = 12.dp, vertical = 0.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Text("Показать ещё ($remaining)", color = UrbexColors.TextSecondary, fontSize = 12.sp, maxLines = 1)
    }
}

@Composable
private fun FilterChipButton(
    label: String,
    selected: Boolean,
    compact: Boolean = false,
    onClick: () -> Unit
) {
    val bgColor by animateColorAsState(
        targetValue = if (selected) UrbexColors.Elevated else UrbexColors.Surface,
        animationSpec = tween(140),
        label = "filterChipBg"
    )
    val borderColor by animateColorAsState(
        targetValue = if (selected) UrbexColors.Green else UrbexColors.Border,
        animationSpec = tween(140),
        label = "filterChipBorder"
    )
    val textColor by animateColorAsState(
        targetValue = if (selected) UrbexColors.TextPrimary else UrbexColors.TextSecondary,
        animationSpec = tween(140),
        label = "filterChipText"
    )
        Text(
            text = label,
            color = textColor,
            fontSize = if (compact) 11.sp else 12.sp,
            fontWeight = FontWeight.Medium,
            modifier = Modifier
                .urbexGlow(
                    color = UrbexColors.GreenBright,
                    radius = 10.dp,
                    cornerRadius = 8.dp,
                    alpha = 0.22f,
                    enabled = selected
                )
                .background(bgColor, RoundedCornerShape(8.dp))
                .border(1.dp, borderColor, RoundedCornerShape(8.dp))
                .urbexBounceClick(0.95f, onClick)
                .padding(
                    horizontal = if (compact) 9.dp else 12.dp,
                    vertical = if (compact) 5.dp else 8.dp
                )
        )
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun ObjectTelemetryCard(
    objectId: String,
    coordsText: String,
    distanceText: String,
    azimuthDeg: Int,
    elevationM: Int,
    authorNodeId: String,
    editorEnabled: Boolean,
    hapticEnabled: Boolean,
    compact: Boolean,
    onFocusOnMap: () -> Unit,
    onMovePointOnMap: () -> Unit
) {
    val clipboard = LocalClipboardManager.current
    val haptic = LocalHapticFeedback.current
    var copiedCoords by remember(objectId) { mutableStateOf(false) }

    LaunchedEffect(copiedCoords) {
        if (copiedCoords) {
            delay(1800L)
            copiedCoords = false
        }
    }

    val cellPadH = if (compact) 11.dp else 14.dp
    val cellPadV = if (compact) 8.dp else 10.dp
    val labelSize = if (compact) 10.sp else 11.sp
    val valueSize = if (compact) 12.sp else 13.sp
    val coordsBg by animateColorAsState(
        targetValue = if (copiedCoords) Color(0xFF132119) else Color(0xFF101513),
        animationSpec = tween(160),
        label = "coordsHeaderBg"
    )

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(UrbexColors.Surface, RoundedCornerShape(12.dp))
            .border(1.dp, UrbexColors.Border, RoundedCornerShape(12.dp))
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .background(coordsBg)
                .combinedClickable(
                    onClick = onFocusOnMap,
                    onLongClick = {
                        clipboard.setText(AnnotatedString(coordsText))
                        if (hapticEnabled) haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        copiedCoords = true
                    }
                )
                .padding(horizontal = cellPadH, vertical = cellPadV),
            verticalArrangement = Arrangement.spacedBy(6.dp)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text(
                    text = "Координаты",
                    color = UrbexColors.TextSecondary,
                    fontSize = labelSize,
                    fontWeight = FontWeight.Medium
                )
                if (copiedCoords) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(4.dp)
                    ) {
                        Icon(
                            Icons.Default.Check,
                            contentDescription = "Скопировано",
                            tint = UrbexColors.GreenBright,
                            modifier = Modifier.size(12.dp)
                        )
                        Text(
                            text = "Скопировано",
                            color = UrbexColors.GreenBright,
                            fontSize = labelSize,
                            fontWeight = FontWeight.SemiBold
                        )
                    }
                } else {
                    Text(
                        text = "На карте →",
                        color = UrbexColors.GreenBright,
                        fontSize = labelSize,
                        fontWeight = FontWeight.SemiBold
                    )
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Row(
                    modifier = Modifier.weight(1f).padding(end = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Box(
                        modifier = Modifier
                            .size(if (compact) 22.dp else 24.dp)
                            .background(Color(0xFF1C160C), RoundedCornerShape(6.dp))
                            .border(1.dp, UrbexColors.Amber.copy(alpha = 0.35f), RoundedCornerShape(6.dp)),
                        contentAlignment = Alignment.Center
                    ) {
                        Icon(
                            Icons.Default.LocationOn,
                            contentDescription = null,
                            tint = UrbexColors.Amber,
                            modifier = Modifier.size(if (compact) 13.dp else 14.dp)
                        )
                    }
                    Text(
                        text = coordsText,
                        fontFamily = FontFamily.Monospace,
                        fontSize = valueSize,
                        fontWeight = FontWeight.Medium,
                        color = UrbexColors.TextPrimary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                }
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(4.dp)
                ) {
                    Icon(
                        Icons.Default.ContentCopy,
                        contentDescription = "Удерживайте для копирования координат",
                        tint = if (copiedCoords) UrbexColors.GreenBright else UrbexColors.TextDim,
                        modifier = Modifier.size(12.dp)
                    )
                    Text(
                        text = "Удержать",
                        color = if (copiedCoords) UrbexColors.GreenBright else UrbexColors.TextDim,
                        fontSize = 10.sp
                    )
                }
            }
        }

        HorizontalDivider(thickness = 1.dp, color = UrbexColors.Border)

        Row(
            modifier = Modifier
                .fillMaxWidth()
                .height(IntrinsicSize.Min)
        ) {
            Column(
                modifier = Modifier
                    .weight(1f)
                    .padding(horizontal = cellPadH, vertical = cellPadV),
                verticalArrangement = Arrangement.spacedBy(2.dp)
            ) {
                Text("Дистанция", color = UrbexColors.TextDim, fontSize = labelSize)
                Text(
                    text = distanceText,
                    fontFamily = FontFamily.Monospace,
                    fontSize = valueSize,
                    fontWeight = FontWeight.Medium,
                    color = UrbexColors.TextPrimary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
            Box(
                modifier = Modifier
                    .width(1.dp)
                    .fillMaxHeight()
                    .background(UrbexColors.Border)
            )
            Column(
                modifier = Modifier
                    .weight(1f)
                    .padding(horizontal = cellPadH, vertical = cellPadV),
                verticalArrangement = Arrangement.spacedBy(2.dp)
            ) {
                Text("Азимут", color = UrbexColors.TextDim, fontSize = labelSize)
                Text(
                    text = "$azimuthDeg°",
                    fontFamily = FontFamily.Monospace,
                    fontSize = valueSize,
                    fontWeight = FontWeight.Medium,
                    color = UrbexColors.Amber,
                    maxLines = 1
                )
            }
        }

        HorizontalDivider(thickness = 1.dp, color = UrbexColors.Border)

        Row(
            modifier = Modifier
                .fillMaxWidth()
                .height(IntrinsicSize.Min)
        ) {
            Column(
                modifier = Modifier
                    .weight(1f)
                    .padding(horizontal = cellPadH, vertical = cellPadV),
                verticalArrangement = Arrangement.spacedBy(2.dp)
            ) {
                Text("Высота", color = UrbexColors.TextDim, fontSize = labelSize)
                Text(
                    text = "$elevationM м",
                    fontFamily = FontFamily.Monospace,
                    fontSize = valueSize,
                    fontWeight = FontWeight.Medium,
                    color = UrbexColors.TextPrimary,
                    maxLines = 1
                )
            }
            Box(
                modifier = Modifier
                    .width(1.dp)
                    .fillMaxHeight()
                    .background(UrbexColors.Border)
            )
            Column(
                modifier = Modifier
                    .weight(1f)
                    .padding(horizontal = cellPadH, vertical = cellPadV),
                verticalArrangement = Arrangement.spacedBy(2.dp)
            ) {
                Text("Узел автора", color = UrbexColors.TextDim, fontSize = labelSize)
                Text(
                    text = authorNodeId,
                    fontFamily = FontFamily.Monospace,
                    fontSize = valueSize,
                    fontWeight = FontWeight.Medium,
                    color = UrbexColors.GreenBright,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }

        if (editorEnabled) {
            HorizontalDivider(thickness = 1.dp, color = UrbexColors.Border)
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(Color(0xFF0E1311))
                    .padding(if (compact) 8.dp else 10.dp)
            ) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(if (compact) 34.dp else 36.dp)
                        .urbexGlow(UrbexColors.Amber, radius = 10.dp, cornerRadius = 8.dp, alpha = 0.18f)
                        .clip(RoundedCornerShape(8.dp))
                        .background(Color(0xFF1A160E), RoundedCornerShape(8.dp))
                        .border(1.dp, UrbexColors.Amber.copy(alpha = 0.6f), RoundedCornerShape(8.dp))
                        .urbexBounceClick(0.96f) { onMovePointOnMap() },
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.Center
                ) {
                    Icon(
                        Icons.Default.OpenWith,
                        contentDescription = null,
                        tint = UrbexColors.Amber,
                        modifier = Modifier.size(if (compact) 13.dp else 14.dp)
                    )
                    Spacer(modifier = Modifier.width(6.dp))
                    Text(
                        text = "Двигать точку на карте",
                        color = UrbexColors.Amber,
                        fontSize = if (compact) 11.sp else 12.sp,
                        fontWeight = FontWeight.SemiBold
                    )
                }
            }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun CopyableCoordinatesChip(
    displayText: String,
    copyText: String,
    hapticEnabled: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    val clipboard = LocalClipboardManager.current
    val haptic = LocalHapticFeedback.current
    var copied by remember(copyText) { mutableStateOf(false) }

    LaunchedEffect(copied) {
        if (copied) {
            delay(1500L)
            copied = false
        }
    }

    Row(
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(4.dp),
        modifier = modifier
            .clip(RoundedCornerShape(4.dp))
            .combinedClickable(
                onClick = onClick,
                onLongClick = {
                    clipboard.setText(AnnotatedString(copyText))
                    if (hapticEnabled) haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                    copied = true
                }
            )
            .padding(vertical = 2.dp)
    ) {
        Icon(
            imageVector = if (copied) Icons.Default.Check else Icons.Default.LocationOn,
            contentDescription = if (copied) "Скопировано" else "На карте",
            tint = if (copied) UrbexColors.GreenBright else UrbexColors.Amber,
            modifier = Modifier.size(11.dp)
        )
        Text(
            text = if (copied) "Скопировано: $copyText" else displayText,
            color = UrbexColors.GreenBright,
            fontFamily = FontFamily.Monospace,
            fontSize = 10.sp,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
    }
}
