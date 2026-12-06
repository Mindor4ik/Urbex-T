package com.urbext.core.ui

import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.AcUnit
import androidx.compose.material.icons.filled.AccountBalance
import androidx.compose.material.icons.filled.Air
import androidx.compose.material.icons.filled.AltRoute
import androidx.compose.material.icons.filled.Anchor
import androidx.compose.material.icons.filled.Apartment
import androidx.compose.material.icons.filled.Archive
import androidx.compose.material.icons.filled.BatteryChargingFull
import androidx.compose.material.icons.filled.Biotech
import androidx.compose.material.icons.filled.Bolt
import androidx.compose.material.icons.filled.BugReport
import androidx.compose.material.icons.filled.Build
import androidx.compose.material.icons.filled.Cable
import androidx.compose.material.icons.filled.Campaign
import androidx.compose.material.icons.filled.Castle
import androidx.compose.material.icons.filled.CellTower
import androidx.compose.material.icons.filled.Church
import androidx.compose.material.icons.filled.Construction
import androidx.compose.material.icons.filled.Dangerous
import androidx.compose.material.icons.filled.Directions
import androidx.compose.material.icons.filled.DirectionsBoat
import androidx.compose.material.icons.filled.DirectionsBus
import androidx.compose.material.icons.filled.DirectionsCar
import androidx.compose.material.icons.filled.DirectionsRailway
import androidx.compose.material.icons.filled.DirectionsSubway
import androidx.compose.material.icons.filled.DirectionsWalk
import androidx.compose.material.icons.filled.Dns
import androidx.compose.material.icons.filled.Domain
import androidx.compose.material.icons.filled.DomainDisabled
import androidx.compose.material.icons.filled.ElectricalServices
import androidx.compose.material.icons.filled.Emergency
import androidx.compose.material.icons.filled.ExitToApp
import androidx.compose.material.icons.filled.Explore
import androidx.compose.material.icons.filled.Factory
import androidx.compose.material.icons.filled.Fence
import androidx.compose.material.icons.filled.FilterDrama
import androidx.compose.material.icons.filled.Flag
import androidx.compose.material.icons.filled.Flight
import androidx.compose.material.icons.filled.Garage
import androidx.compose.material.icons.filled.GpsFixed
import androidx.compose.material.icons.filled.Groups
import androidx.compose.material.icons.filled.Handyman
import androidx.compose.material.icons.filled.Hardware
import androidx.compose.material.icons.filled.HealthAndSafety
import androidx.compose.material.icons.filled.Hotel
import androidx.compose.material.icons.filled.Hub
import androidx.compose.material.icons.filled.Inventory
import androidx.compose.material.icons.filled.Inventory2
import androidx.compose.material.icons.filled.Landscape
import androidx.compose.material.icons.filled.Lightbulb
import androidx.compose.material.icons.filled.LocalFireDepartment
import androidx.compose.material.icons.filled.LocalGasStation
import androidx.compose.material.icons.filled.LocalHospital
import androidx.compose.material.icons.filled.LocalParking
import androidx.compose.material.icons.filled.LocalShipping
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.MedicalServices
import androidx.compose.material.icons.filled.Medication
import androidx.compose.material.icons.filled.Memory
import androidx.compose.material.icons.filled.NightsStay
import androidx.compose.material.icons.filled.NotificationsActive
import androidx.compose.material.icons.filled.Park
import androidx.compose.material.icons.filled.Place
import androidx.compose.material.icons.filled.Power
import androidx.compose.material.icons.filled.Radar
import androidx.compose.material.icons.filled.RocketLaunch
import androidx.compose.material.icons.filled.School
import androidx.compose.material.icons.filled.Science
import androidx.compose.material.icons.filled.Security
import androidx.compose.material.icons.filled.Sensors
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.SettingsInputAntenna
import androidx.compose.material.icons.filled.Shield
import androidx.compose.material.icons.filled.ShowChart
import androidx.compose.material.icons.filled.Speed
import androidx.compose.material.icons.filled.Stadium
import androidx.compose.material.icons.filled.Storage
import androidx.compose.material.icons.filled.Storefront
import androidx.compose.material.icons.filled.Subway
import androidx.compose.material.icons.filled.Terrain
import androidx.compose.material.icons.filled.TheaterComedy
import androidx.compose.material.icons.filled.Thermostat
import androidx.compose.material.icons.filled.TrackChanges
import androidx.compose.material.icons.filled.Train
import androidx.compose.material.icons.filled.Videocam
import androidx.compose.material.icons.filled.ViewColumn
import androidx.compose.material.icons.filled.Visibility
import androidx.compose.material.icons.filled.VpnKey
import androidx.compose.material.icons.filled.Warehouse
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material.icons.filled.Water
import androidx.compose.material.icons.filled.WaterDamage
import androidx.compose.material.icons.filled.WaterDrop
import androidx.compose.material.icons.filled.Waves
import androidx.compose.material.icons.filled.WbSunny
import androidx.compose.material.icons.filled.Wifi
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.geometry.isSpecified
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.asAndroidPath
import androidx.compose.ui.graphics.drawscope.CanvasDrawScope
import androidx.compose.ui.graphics.drawscope.translate
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.graphics.vector.VectorGroup
import androidx.compose.ui.graphics.vector.VectorNode
import androidx.compose.ui.graphics.vector.VectorPainter
import androidx.compose.ui.graphics.vector.VectorPath
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.graphics.Canvas as ComposeCanvas
import com.urbext.domain.model.ObjectIcon
import java.util.concurrent.ConcurrentHashMap
import kotlin.math.roundToInt

fun ObjectIcon.vector(): ImageVector = when (this) {
    ObjectIcon.FACTORY -> Icons.Default.Factory
    ObjectIcon.BUNKER -> Icons.Default.Shield
    ObjectIcon.BUILDING -> Icons.Default.Apartment
    ObjectIcon.TOWER -> Icons.Default.CellTower
    ObjectIcon.TUNNEL -> Icons.Default.DirectionsSubway
    ObjectIcon.WAREHOUSE -> Icons.Default.Warehouse
    ObjectIcon.POWER -> Icons.Default.Bolt
    ObjectIcon.BOILER -> Icons.Default.LocalFireDepartment
    ObjectIcon.WATER -> Icons.Default.WaterDrop
    ObjectIcon.FUEL -> Icons.Default.LocalGasStation
    ObjectIcon.RADAR -> Icons.Default.Radar
    ObjectIcon.RADIATION -> Icons.Default.Science
    ObjectIcon.HAZARD -> Icons.Default.Warning
    ObjectIcon.SKULL -> Icons.Default.Dangerous
    ObjectIcon.OBSERVATION -> Icons.Default.Visibility
    ObjectIcon.GATE -> Icons.Default.Lock
    ObjectIcon.CRANE -> Icons.Default.Construction
    ObjectIcon.HOSPITAL -> Icons.Default.LocalHospital
    ObjectIcon.AIRFIELD -> Icons.Default.Flight
    ObjectIcon.PORT -> Icons.Default.DirectionsBoat
    ObjectIcon.SHAFT -> Icons.Default.Terrain
    ObjectIcon.WORKSHOP -> Icons.Default.Build
    ObjectIcon.CAMERA -> Icons.Default.Videocam
    ObjectIcon.PIN -> Icons.Default.Place
    ObjectIcon.MILITARY -> Icons.Default.Flag
    ObjectIcon.SILO -> Icons.Default.RocketLaunch
    ObjectIcon.LAB -> Icons.Default.Biotech
    ObjectIcon.BIOHAZARD -> Icons.Default.BugReport
    ObjectIcon.ANTENNA -> Icons.Default.Sensors
    ObjectIcon.TRAIN -> Icons.Default.Train
    ObjectIcon.BRIDGE -> Icons.Default.AltRoute
    ObjectIcon.DAM -> Icons.Default.Waves
    ObjectIcon.MONUMENT -> Icons.Default.AccountBalance
    ObjectIcon.SCHOOL -> Icons.Default.School
    ObjectIcon.HOTEL -> Icons.Default.Hotel
    ObjectIcon.RUINS -> Icons.Default.DomainDisabled
    ObjectIcon.SHELTER -> Icons.Default.HealthAndSafety
    ObjectIcon.FIRE -> Icons.Default.Emergency
    ObjectIcon.COMPASS -> Icons.Default.Explore
    ObjectIcon.STASH -> Icons.Default.Inventory2
    ObjectIcon.SUBSTATION -> Icons.Default.ElectricalServices
    ObjectIcon.COOLING -> Icons.Default.FilterDrama
    ObjectIcon.CISTERN -> Icons.Default.Storage
    ObjectIcon.ELEVATOR -> Icons.Default.Domain
    ObjectIcon.HANGAR -> Icons.Default.Garage
    ObjectIcon.CHECKPOINT -> Icons.Default.Security
    ObjectIcon.BARRACKS -> Icons.Default.Groups
    ObjectIcon.RANGE -> Icons.Default.GpsFixed
    ObjectIcon.SEARCHLIGHT -> Icons.Default.WbSunny
    ObjectIcon.MUNITION -> Icons.Default.Inventory
    ObjectIcon.METRO -> Icons.Default.Subway
    ObjectIcon.VENT -> Icons.Default.Air
    ObjectIcon.DRAINAGE -> Icons.Default.Water
    ObjectIcon.CATACOMB -> Icons.Default.Hub
    ObjectIcon.VAULT -> Icons.Default.VpnKey
    ObjectIcon.DEPOT -> Icons.Default.DirectionsRailway
    ObjectIcon.BRIDGE_RAIL -> Icons.Default.ViewColumn
    ObjectIcon.PIER -> Icons.Default.Anchor
    ObjectIcon.LIGHTHOUSE -> Icons.Default.Lightbulb
    ObjectIcon.QUARRY -> Icons.Default.Landscape
    ObjectIcon.MINE_CART -> Icons.Default.Hardware
    ObjectIcon.OIL_RIG -> Icons.Default.Speed
    ObjectIcon.PIPELINE -> Icons.Default.Cable
    ObjectIcon.MORGUE -> Icons.Default.MedicalServices
    ObjectIcon.SANATORIUM -> Icons.Default.Park
    ObjectIcon.CHURCH -> Icons.Default.Church
    ObjectIcon.CASTLE -> Icons.Default.Castle
    ObjectIcon.THEATER -> Icons.Default.TheaterComedy
    ObjectIcon.STADIUM -> Icons.Default.Stadium
    ObjectIcon.MALL -> Icons.Default.Storefront
    ObjectIcon.GENERATOR -> Icons.Default.BatteryChargingFull
    ObjectIcon.EVAC -> Icons.Default.ExitToApp
    ObjectIcon.WATER_TOWER -> Icons.Default.WaterDamage
    ObjectIcon.SATELLITE_DISH -> Icons.Default.SettingsInputAntenna
    ObjectIcon.DATACENTER -> Icons.Default.Dns
    ObjectIcon.ARCHIVE_VAULT -> Icons.Default.Archive
    ObjectIcon.BUS_DEPOT -> Icons.Default.DirectionsBus
    ObjectIcon.TRUCK_YARD -> Icons.Default.LocalShipping
    ObjectIcon.PARKING -> Icons.Default.LocalParking
    ObjectIcon.SIGNPOST -> Icons.Default.Directions
    ObjectIcon.PERIMETER -> Icons.Default.Fence
    ObjectIcon.TRANSFORMER -> Icons.Default.Power
    ObjectIcon.COLD_STORAGE -> Icons.Default.AcUnit
    ObjectIcon.OBSERVATORY -> Icons.Default.NightsStay
    ObjectIcon.REACTOR -> Icons.Default.TrackChanges
    ObjectIcon.CLINIC -> Icons.Default.Medication
    ObjectIcon.BOILER_GAUGE -> Icons.Default.Thermostat
    ObjectIcon.TELEMETRY -> Icons.Default.ShowChart
    ObjectIcon.SIREN -> Icons.Default.Campaign
    ObjectIcon.WIFI_NODE -> Icons.Default.Wifi
    ObjectIcon.MACHINERY -> Icons.Default.Settings
    ObjectIcon.DEMOLITION -> Icons.Default.Handyman
    ObjectIcon.TRAIL -> Icons.Default.DirectionsWalk
    ObjectIcon.VEHICLE_GRAVEYARD -> Icons.Default.DirectionsCar
    ObjectIcon.CONTROL_ROOM -> Icons.Default.Memory
    ObjectIcon.ALARM_POST -> Icons.Default.NotificationsActive
}

private sealed interface CachedVectorNode {
    data class Group(
        val rotation: Float,
        val pivotX: Float,
        val pivotY: Float,
        val scaleX: Float,
        val scaleY: Float,
        val translationX: Float,
        val translationY: Float,
        val clipPath: Path?,
        val children: List<CachedVectorNode>
    ) : CachedVectorNode

    data class PathCmd(
        val path: Path,
        val hasFill: Boolean,
        val fillAlpha: Float,
        val hasStroke: Boolean,
        val strokeAlpha: Float,
        val strokeLineWidth: Float,
        val strokeCap: Paint.Cap,
        val strokeJoin: Paint.Join,
        val strokeMiter: Float
    ) : CachedVectorNode
}

private data class CachedVectorIcon(
    val viewportWidth: Float,
    val viewportHeight: Float,
    val root: CachedVectorNode.Group
)

private val cachedVectorIcons = ConcurrentHashMap<ObjectIcon, CachedVectorIcon>()

private fun compileVectorGroup(group: VectorGroup): CachedVectorNode.Group {
    val clipPath = if (group.clipPathData.isNotEmpty()) {
        Path().apply {
            set(PathParser().addPathNodes(group.clipPathData).toPath().asAndroidPath())
        }
    } else {
        null
    }
    val children = ArrayList<CachedVectorNode>(group.size)
    for (node: VectorNode in group) {
        when (node) {
            is VectorGroup -> children.add(compileVectorGroup(node))
            is VectorPath -> {
                val androidPath = Path().apply {
                    set(PathParser().addPathNodes(node.pathData).toPath().asAndroidPath())
                    fillType = if (node.pathFillType == PathFillType.EvenOdd) {
                        Path.FillType.EVEN_ODD
                    } else {
                        Path.FillType.WINDING
                    }
                }
                val cap = when (node.strokeLineCap) {
                    StrokeCap.Round -> Paint.Cap.ROUND
                    StrokeCap.Square -> Paint.Cap.SQUARE
                    else -> Paint.Cap.BUTT
                }
                val join = when (node.strokeLineJoin) {
                    StrokeJoin.Round -> Paint.Join.ROUND
                    StrokeJoin.Bevel -> Paint.Join.BEVEL
                    else -> Paint.Join.MITER
                }
                children.add(
                    CachedVectorNode.PathCmd(
                        path = androidPath,
                        hasFill = node.fill != null,
                        fillAlpha = node.fillAlpha.coerceIn(0f, 1f),
                        hasStroke = node.stroke != null && node.strokeLineWidth > 0f,
                        strokeAlpha = node.strokeAlpha.coerceIn(0f, 1f),
                        strokeLineWidth = node.strokeLineWidth,
                        strokeCap = cap,
                        strokeJoin = join,
                        strokeMiter = node.strokeLineMiter
                    )
                )
            }
        }
    }
    return CachedVectorNode.Group(
        rotation = group.rotation,
        pivotX = group.pivotX,
        pivotY = group.pivotY,
        scaleX = group.scaleX,
        scaleY = group.scaleY,
        translationX = group.translationX,
        translationY = group.translationY,
        clipPath = clipPath,
        children = children
    )
}

private fun getCachedVectorIcon(icon: ObjectIcon): CachedVectorIcon {
    return cachedVectorIcons.getOrPut(icon) {
        val vector = icon.vector()
        CachedVectorIcon(
            viewportWidth = vector.viewportWidth.coerceAtLeast(1f),
            viewportHeight = vector.viewportHeight.coerceAtLeast(1f),
            root = compileVectorGroup(vector.root)
        )
    }
}

private fun drawCachedGroup(
    canvas: Canvas,
    group: CachedVectorNode.Group,
    fillPaint: Paint,
    strokePaint: Paint,
    colorInt: Int,
    baseAlpha: Int
) {
    val hasTransform = group.rotation != 0f ||
        group.scaleX != 1f ||
        group.scaleY != 1f ||
        group.translationX != 0f ||
        group.translationY != 0f
    val needsSave = hasTransform || group.clipPath != null
    if (needsSave) {
        canvas.save()
        if (hasTransform) {
            canvas.translate(group.pivotX + group.translationX, group.pivotY + group.translationY)
            if (group.rotation != 0f) {
                canvas.rotate(group.rotation)
            }
            if (group.scaleX != 1f || group.scaleY != 1f) {
                canvas.scale(group.scaleX, group.scaleY)
            }
            canvas.translate(-group.pivotX, -group.pivotY)
        }
        group.clipPath?.let { canvas.clipPath(it) }
    }

    for (child in group.children) {
        when (child) {
            is CachedVectorNode.Group -> drawCachedGroup(canvas, child, fillPaint, strokePaint, colorInt, baseAlpha)
            is CachedVectorNode.PathCmd -> {
                if (child.hasFill) {
                    fillPaint.color = colorInt
                    fillPaint.alpha = (baseAlpha * child.fillAlpha).roundToInt().coerceIn(0, 255)
                    canvas.drawPath(child.path, fillPaint)
                }
                if (child.hasStroke) {
                    strokePaint.color = colorInt
                    strokePaint.alpha = (baseAlpha * child.strokeAlpha).roundToInt().coerceIn(0, 255)
                    strokePaint.strokeWidth = child.strokeLineWidth
                    strokePaint.strokeCap = child.strokeCap
                    strokePaint.strokeJoin = child.strokeJoin
                    strokePaint.strokeMiter = child.strokeMiter
                    canvas.drawPath(child.path, strokePaint)
                }
            }
        }
    }

    if (needsSave) {
        canvas.restore()
    }
}

/**
 * Draws the exact Material [ImageVector] glyph for any [ObjectIcon] onto an Android [Canvas],
 * matching the editor and object detail icons 1:1 on MapLibre badge and circular pin bitmaps.
 */
fun drawObjectIconOnCanvas(
    canvas: Canvas,
    icon: ObjectIcon,
    cx: Float,
    cy: Float,
    sizePx: Float,
    colorInt: Int
) {
    val cached = getCachedVectorIcon(icon)
    val maxViewport = maxOf(cached.viewportWidth, cached.viewportHeight, 1f)
    val scale = (sizePx / maxViewport).coerceAtLeast(0.05f)
    val left = cx - cached.viewportWidth * scale * 0.5f
    val top = cy - cached.viewportHeight * scale * 0.5f

    val baseAlpha = android.graphics.Color.alpha(colorInt)
    val fillPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    val strokePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
    }

    canvas.save()
    canvas.translate(left, top)
    canvas.scale(scale, scale)
    drawCachedGroup(canvas, cached.root, fillPaint, strokePaint, colorInt, baseAlpha)
    canvas.restore()
}

/**
 * Renders a Compose [VectorPainter] (created via [rememberVectorPainter]) directly onto an
 * Android [Canvas] using [CanvasDrawScope] so MapLibre markers render bit-for-bit identically to
 * Jetpack Compose `Icon(icon.vector())` in the editor and object cards.
 */
fun drawVectorPainterOnCanvas(
    canvas: Canvas,
    painter: VectorPainter,
    density: Density,
    layoutDirection: LayoutDirection,
    cx: Float,
    cy: Float,
    sizePx: Float,
    colorInt: Int
) {
    val intrinsic = painter.intrinsicSize
    val aspect = if (intrinsic.isSpecified && intrinsic.height > 0f && intrinsic.width > 0f) {
        intrinsic.width / intrinsic.height
    } else {
        1f
    }
    val drawW = if (aspect >= 1f) sizePx else sizePx * aspect
    val drawH = if (aspect >= 1f) sizePx / aspect else sizePx
    val left = cx - drawW * 0.5f
    val top = cy - drawH * 0.5f
    val alpha = (android.graphics.Color.alpha(colorInt) / 255f).coerceIn(0f, 1f)

    val drawScope = CanvasDrawScope()
    drawScope.draw(
        density = density,
        layoutDirection = layoutDirection,
        canvas = ComposeCanvas(canvas),
        size = Size(canvas.width.toFloat(), canvas.height.toFloat())
    ) {
        translate(left = left, top = top) {
            with(painter) {
                draw(
                    size = Size(drawW, drawH),
                    alpha = alpha,
                    colorFilter = ColorFilter.tint(Color(colorInt))
                )
            }
        }
    }
}
