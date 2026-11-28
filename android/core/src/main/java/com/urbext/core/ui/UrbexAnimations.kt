package com.urbext.core.ui

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.LocalIndication
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Switch
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawWithCache
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin

private class CachedGlowLayer(
    val color: Color,
    val topLeft: Offset,
    val size: Size,
    val cornerRadius: CornerRadius,
    val strokeStyle: Stroke
)

// 7-band GPU-cached Gaussian-falloff outward Stroke rings calibrated against CSS `box-shadow: 0 0 Rpx`.
// Parallel-offset Stroke rings never bleed inside transparent outlined buttons, allocate zero Path objects,
// avoid Skia ClipOp.Difference stencil clipping, and paint each pixel ~1x instead of 7x overdraw.
private val GLOW_STOP_FRACTIONS = floatArrayOf(0f, 0.10f, 0.22f, 0.36f, 0.52f, 0.68f, 0.84f, 1.00f)
private val GLOW_LAYER_WEIGHTS = floatArrayOf(0.82f, 0.56f, 0.36f, 0.22f, 0.12f, 0.06f, 0.025f)

/**
 * Zero-lag GPU-cached outer bloom (1:1 visual parity with Web CSS `box-shadow: 0 0 Rpx rgba(...)`).
 * Uses `drawWithCache` + parallel-offset `Stroke` rings strictly outside [0, w] x [0, h] with zero
 * native blur passes, zero Path/stencil clipping, and zero per-frame allocations.
 * Place before .clip() / .background() so the halo renders cleanly outside the element bounds.
 */
fun Modifier.urbexGlow(
    color: Color,
    radius: Dp = 16.dp,
    cornerRadius: Dp = 12.dp,
    alpha: Float = 0.30f,
    enabled: Boolean = true
): Modifier {
    if (!enabled || alpha <= 0f || radius <= 0.dp) return this
    val clampedAlpha = alpha.coerceIn(0f, 1f)
    return this.drawWithCache {
        val radiusPx = radius.toPx()
        val cornerPx = cornerRadius.toPx()
        if (radiusPx <= 0.5f || size.width <= 0f || size.height <= 0f) {
            onDrawBehind {}
        } else {
            val layers = Array(GLOW_LAYER_WEIGHTS.size) { idx ->
                val innerDist = radiusPx * GLOW_STOP_FRACTIONS[idx]
                val overlapPx = if (idx < GLOW_LAYER_WEIGHTS.lastIndex) 0.45f else 0f
                val outerDist = maxOf(radiusPx * GLOW_STOP_FRACTIONS[idx + 1] + overlapPx, innerDist + 1f)
                val strokeW = outerDist - innerDist
                val midDist = (innerDist + outerDist) * 0.5f
                val bandAlpha = (clampedAlpha * GLOW_LAYER_WEIGHTS[idx]).coerceIn(0f, 1f)
                val r = (cornerPx + midDist).coerceAtLeast(0f)
                CachedGlowLayer(
                    color = color.copy(alpha = bandAlpha),
                    topLeft = Offset(-midDist, -midDist),
                    size = Size(size.width + midDist * 2f, size.height + midDist * 2f),
                    cornerRadius = CornerRadius(r, r),
                    strokeStyle = Stroke(width = strokeW)
                )
            }
            onDrawBehind {
                for (i in layers.indices) {
                    val layer = layers[i]
                    drawRoundRect(
                        color = layer.color,
                        topLeft = layer.topLeft,
                        size = layer.size,
                        cornerRadius = layer.cornerRadius,
                        style = layer.strokeStyle
                    )
                }
            }
        }
    }
}

fun Modifier.urbexCardGlow(
    color: Color = UrbexColors.Green,
    cornerRadius: Dp = 12.dp,
    alpha: Float = 0.17f,
    radius: Dp = 18.dp,
    enabled: Boolean = true
): Modifier = urbexGlow(
    color = color,
    radius = radius,
    cornerRadius = cornerRadius,
    alpha = alpha,
    enabled = enabled
)

/**
 * Tactile filled CTA button without Material3's hidden 48.dp minimumInteractiveComponentSize wrapper,
 * ensuring the outer glow matches the visible button dimensions and corner radius 1:1.
 */
@Composable
fun UrbexFilledButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    height: Dp = 40.dp,
    cornerRadius: Dp = 9.dp,
    containerColor: Color = UrbexColors.Green,
    disabledContainerColor: Color = UrbexColors.Elevated,
    border: BorderStroke? = null,
    enabled: Boolean = true,
    glowColor: Color? = UrbexColors.GreenBright,
    glowRadius: Dp = 14.dp,
    glowAlpha: Float = 0.32f,
    contentPadding: PaddingValues = PaddingValues(horizontal = 12.dp, vertical = 0.dp),
    content: @Composable RowScope.() -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    val shape = RoundedCornerShape(cornerRadius)
    val effectiveBg = if (enabled) containerColor else disabledContainerColor
    Row(
        modifier = modifier
            .height(height)
            .urbexScaleOnPress(interactionSource, 0.96f)
            .then(
                if (enabled && glowColor != null && glowAlpha > 0f && glowRadius > 0.dp) {
                    Modifier.urbexGlow(
                        color = glowColor,
                        radius = glowRadius,
                        cornerRadius = cornerRadius,
                        alpha = glowAlpha,
                        enabled = true
                    )
                } else {
                    Modifier
                }
            )
            .clip(shape)
            .background(effectiveBg, shape)
            .then(if (border != null) Modifier.border(border, shape) else Modifier)
            .clickable(
                interactionSource = interactionSource,
                indication = LocalIndication.current,
                enabled = enabled,
                role = Role.Button,
                onClick = onClick
            )
            .padding(contentPadding),
        horizontalArrangement = Arrangement.Center,
        verticalAlignment = Alignment.CenterVertically,
        content = content
    )
}

/**
 * Tactile outlined button with optional colored-border glow matching its exact dimensions and corner radius 1:1.
 * Leaves dark neutral outlines unlit unless `glowColor` is explicitly supplied.
 */
@Composable
fun UrbexOutlineButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    height: Dp = 40.dp,
    cornerRadius: Dp = 9.dp,
    containerColor: Color = Color.Transparent,
    borderColor: Color = UrbexColors.BorderStrong,
    borderWidth: Dp = 1.dp,
    enabled: Boolean = true,
    glowColor: Color? = null,
    glowRadius: Dp = 10.dp,
    glowAlpha: Float = 0.24f,
    contentPadding: PaddingValues = PaddingValues(horizontal = 10.dp, vertical = 0.dp),
    content: @Composable RowScope.() -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    val shape = RoundedCornerShape(cornerRadius)
    val activeBorder = if (enabled) borderColor else borderColor.copy(alpha = 0.45f)
    Row(
        modifier = modifier
            .height(height)
            .urbexScaleOnPress(interactionSource, 0.96f)
            .then(
                if (enabled && glowColor != null && glowAlpha > 0f && glowRadius > 0.dp) {
                    Modifier.urbexGlow(
                        color = glowColor,
                        radius = glowRadius,
                        cornerRadius = cornerRadius,
                        alpha = glowAlpha,
                        enabled = true
                    )
                } else {
                    Modifier
                }
            )
            .clip(shape)
            .background(containerColor, shape)
            .border(borderWidth, activeBorder, shape)
            .clickable(
                interactionSource = interactionSource,
                indication = LocalIndication.current,
                enabled = enabled,
                role = Role.Button,
                onClick = onClick
            )
            .padding(contentPadding),
        horizontalArrangement = Arrangement.Center,
        verticalAlignment = Alignment.CenterVertically,
        content = content
    )
}

fun Modifier.urbexBounceClick(
    pressedScale: Float = 0.96f,
    onClick: () -> Unit
): Modifier = composed {
    val interactionSource = remember { MutableInteractionSource() }
    val isPressed by interactionSource.collectIsPressedAsState()
    val scaleState = animateFloatAsState(
        targetValue = if (isPressed) pressedScale else 1f,
        animationSpec = spring(
            dampingRatio = Spring.DampingRatioMediumBouncy,
            stiffness = Spring.StiffnessMedium
        ),
        label = "urbexPressScale"
    )
    this
        .graphicsLayer {
            val s = scaleState.value
            scaleX = s
            scaleY = s
        }
        .clickable(
            interactionSource = interactionSource,
            indication = null,
            onClick = onClick
        )
}

fun Modifier.urbexScaleOnPress(
    interactionSource: MutableInteractionSource,
    pressedScale: Float = 0.94f
): Modifier = composed {
    val isPressed by interactionSource.collectIsPressedAsState()
    val scaleState = animateFloatAsState(
        targetValue = if (isPressed) pressedScale else 1f,
        animationSpec = spring(
            dampingRatio = Spring.DampingRatioMediumBouncy,
            stiffness = Spring.StiffnessMedium
        ),
        label = "urbexButtonPressScale"
    )
    this.graphicsLayer {
        val s = scaleState.value
        scaleX = s
        scaleY = s
    }
}

private val UrbexTileEaseOut = CubicBezierEasing(0.22f, 1f, 0.36f, 1f)

/**
 * Smooth GPU-only staggered tile/card entrance animation when opening a tab or subview.
 * Uses a single Animatable + graphicsLayer so per-frame updates incur zero recompositions,
 * and outer urbexGlow halos placed after this modifier animate together without clipping.
 */
fun Modifier.urbexTileEnter(
    index: Int = 0,
    delayStepMs: Int = 26,
    maxCascadeItems: Int = 10,
    offsetDp: Dp = 12.dp,
    durationMs: Int = 240,
    enabled: Boolean = true
): Modifier {
    if (!enabled) return this
    return composed {
        val safeIndex = index.coerceAtLeast(0)
        val isCascade = safeIndex < maxCascadeItems
        val targetDelay = if (isCascade) safeIndex * delayStepMs else 0
        val targetDuration = if (isCascade) durationMs else (durationMs * 2 / 3).coerceAtLeast(130)
        val initialOffsetPx = with(LocalDensity.current) {
            (if (isCascade) offsetDp else offsetDp * 0.5f).toPx()
        }
        val progress = remember { Animatable(0f) }
        LaunchedEffect(Unit) {
            if (targetDelay > 0) {
                delay(targetDelay.toLong())
            }
            progress.animateTo(
                targetValue = 1f,
                animationSpec = tween(durationMillis = targetDuration, easing = UrbexTileEaseOut)
            )
        }
        this.graphicsLayer {
            val p = progress.value
            alpha = p
            translationY = (1f - p) * initialOffsetPx
            val s = 0.978f + 0.022f * p
            scaleX = s
            scaleY = s
        }
    }
}

private data class SparkRaySpec(
    val angleRad: Float,
    val distanceFactor: Float,
    val sizeDp: Float,
    val color: Color
)

private data class ElectricArcSpec(
    val angleRad: Float,
    val lengthFactor: Float,
    val jitterSign: Float,
    val color: Color
)

private val SparkPalette = listOf(
    Color(0xFFFFF3B0),
    Color(0xFFFFD166),
    Color(0xFFFFB703),
    Color(0xFFFB8500),
    Color(0xFFFF6B00)
)

private val SparkRaySpecs = List(14) { idx ->
    val baseAngle = (2.0 * PI * idx) / 14.0
    val jitter = ((idx % 3) - 1) * 0.16
    SparkRaySpec(
        angleRad = (baseAngle + jitter).toFloat(),
        distanceFactor = 0.72f + (idx % 4) * 0.22f,
        sizeDp = 1.6f + (idx % 3) * 0.55f,
        color = SparkPalette[idx % SparkPalette.size]
    )
}

private val ElectricArcSpecs = listOf(
    ElectricArcSpec(-2.35f, 0.95f, 1f, Color(0xFFFFF3B0)),
    ElectricArcSpec(-0.65f, 1.05f, -1f, Color(0xFFFFB703)),
    ElectricArcSpec(0.55f, 1.00f, 1f, Color(0xFFFFF3B0)),
    ElectricArcSpec(2.25f, 0.90f, -1f, Color(0xFFFB8500))
)

/**
 * Material3 [Switch] enhanced with a crisp burst of yellow-orange electric sparks and micro arcs
 * radiating from the thumb whenever switched from OFF -> ON.
 */
@Composable
fun UrbexSparkSwitch(
    checked: Boolean,
    onCheckedChange: ((Boolean) -> Unit)?,
    modifier: Modifier = Modifier,
    enabled: Boolean = true
) {
    var previousChecked by remember { mutableStateOf(checked) }
    val burstProgress = remember { Animatable(1f) }
    val arcPath = remember { Path() }

    LaunchedEffect(checked) {
        val turnedOn = !previousChecked && checked
        previousChecked = checked
        if (turnedOn) {
            burstProgress.snapTo(0f)
            burstProgress.animateTo(
                targetValue = 1f,
                animationSpec = tween(durationMillis = 480, easing = LinearEasing)
            )
        } else if (!checked && burstProgress.value < 1f) {
            burstProgress.snapTo(1f)
        }
    }

    Box(
        modifier = modifier.drawWithContent {
            drawContent()
            val t = burstProgress.value
            if (t < 0.999f) {
                val originX = size.width * 0.71f
                val originY = size.height * 0.5f
                val maxTravelPx = 22.dp.toPx()
                val arcReachPx = 17.dp.toPx()

                // Brief warm amber-gold flash at thumb on activation
                if (t < 0.38f) {
                    val flashAlpha = (1f - t / 0.38f) * 0.58f
                    val flashRadius = 19.dp.toPx() * (0.65f + t * 0.9f)
                    drawCircle(
                        brush = Brush.radialGradient(
                            colors = listOf(
                                Color(0xFFFFF3B0).copy(alpha = flashAlpha),
                                Color(0xFFFF9F1C).copy(alpha = flashAlpha * 0.55f),
                                Color.Transparent
                            ),
                            center = Offset(originX, originY),
                            radius = flashRadius
                        ),
                        radius = flashRadius,
                        center = Offset(originX, originY)
                    )
                }

                // Jagged yellow-orange electric arcs during the first 60% of burst
                if (t < 0.62f) {
                    val arcAlpha = (1f - t / 0.62f).coerceIn(0f, 1f)
                    val arcWidth = 1.6.dp.toPx()
                    val jitterBase = 3.6.dp.toPx()
                    for (spec in ElectricArcSpecs) {
                        val cosA = cos(spec.angleRad)
                        val sinA = sin(spec.angleRad)
                        val perpX = -sinA
                        val perpY = cosA
                        val reach = arcReachPx * spec.lengthFactor * (0.45f + 0.55f * (t / 0.62f))
                        val startD = 4.dp.toPx()
                        val d1 = startD + (reach - startD) * 0.34f
                        val d2 = startD + (reach - startD) * 0.68f
                        val j1 = jitterBase * spec.jitterSign * (1f - t)
                        val j2 = -jitterBase * 0.8f * spec.jitterSign * (1f - t)

                        arcPath.reset()
                        arcPath.moveTo(originX + cosA * startD, originY + sinA * startD)
                        arcPath.lineTo(originX + cosA * d1 + perpX * j1, originY + sinA * d1 + perpY * j1)
                        arcPath.lineTo(originX + cosA * d2 + perpX * j2, originY + sinA * d2 + perpY * j2)
                        arcPath.lineTo(originX + cosA * reach, originY + sinA * reach)

                        drawPath(
                            path = arcPath,
                            color = spec.color.copy(alpha = arcAlpha),
                            style = Stroke(
                                width = arcWidth,
                                cap = StrokeCap.Round,
                                join = StrokeJoin.Round
                            )
                        )
                    }
                }

                // Radiating yellow-orange spark streaks + bright ember tips
                val ease = 1f - (1f - t) * (1f - t)
                val trailLag = (ease - 0.14f).coerceAtLeast(0f)
                val gravityY = 5.dp.toPx() * t * t
                val sparkAlpha = (1f - t * t).coerceIn(0f, 1f)
                for (ray in SparkRaySpecs) {
                    val cosA = cos(ray.angleRad)
                    val sinA = sin(ray.angleRad)
                    val baseOffset = 4.dp.toPx()
                    val headDist = baseOffset + maxTravelPx * ray.distanceFactor * ease
                    val tailDist = baseOffset + maxTravelPx * ray.distanceFactor * trailLag
                    val hx = originX + cosA * headDist
                    val hy = originY + sinA * headDist + gravityY
                    val tx = originX + cosA * tailDist
                    val ty = originY + sinA * tailDist + gravityY * 0.7f
                    val strokePx = ray.sizeDp.dp.toPx()

                    drawLine(
                        color = ray.color.copy(alpha = sparkAlpha),
                        start = Offset(tx, ty),
                        end = Offset(hx, hy),
                        strokeWidth = strokePx,
                        cap = StrokeCap.Round
                    )
                    drawCircle(
                        color = Color(0xFFFFF8D6).copy(alpha = sparkAlpha * 0.9f),
                        radius = strokePx * 0.55f,
                        center = Offset(hx, hy)
                    )
                }
            }
        },
        contentAlignment = Alignment.Center
    ) {
        Switch(
            checked = checked,
            onCheckedChange = onCheckedChange,
            enabled = enabled
        )
    }
}
