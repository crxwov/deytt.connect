package space.deytt.connect

import android.animation.ArgbEvaluator
import android.app.Activity
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.view.Gravity
import android.view.MotionEvent
import android.view.View
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import space.deytt.connect.AppLanguage.uiCopy
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.mono

internal fun updateTabWeights(weights: FloatArray, position: Int, offset: Float) {
    val left = position.coerceIn(weights.indices)
    val fraction = if (left == weights.lastIndex || !offset.isFinite()) 0f else offset.coerceIn(0f, 1f)
    weights.fill(0f)
    weights[left] = 1f - fraction
    if (fraction > 0f) weights[left + 1] = fraction
}

internal class StyledNavigation(
    private val host: Activity,
    initialPage: Int,
    private val onSelect: (Int) -> Unit,
) : FrameLayout(host) {
    private val labels = listOf("Главная", "Маршруты", "Профиль", "Настройки").map { host.uiCopy(it) }
    private val materialTabs = mutableListOf<MaterialTab>()
    private var materialRow: LinearLayout? = null
    private val palette = materialPalette()
    private val emphasis = FloatArray(labels.size) { if (it == initialPage) 1f else 0f }
    private val evaluator = ArgbEvaluator()
    private val signalTabs = mutableListOf<SignalTab>()

    init {
        clipChildren = false
        clipToPadding = false

        if (DeyttUi.style == InterfaceStyle.MATERIAL) {
            addView(createMaterialNavigation(initialPage), LayoutParams(LayoutParams.MATCH_PARENT, host.dp(MATERIAL_HEIGHT_DP), Gravity.BOTTOM))
        } else {
            addView(createSignalNavigation(initialPage), LayoutParams(LayoutParams.MATCH_PARENT, host.dp(SIGNAL_HEIGHT_DP)))
        }
    }

    fun onPagerSelected(pos: Int) {
        if (pos !in labels.indices) return

        if (materialRow != null) {
            materialTabs.forEachIndexed { index, tab -> tab.item.isSelected = index == pos }
        } else {
            setSignalSelection(pos)
        }
    }

    fun setPageOffset(pos: Int, off: Float) {
        if (materialRow == null) return

        updateTabWeights(emphasis, pos, off)
        applyMaterialLayout()
    }

    private fun createMaterialNavigation(initialPage: Int): View {
        val icons = intArrayOf(
            R.drawable.ms_home,
            R.drawable.ms_public,
            R.drawable.ms_person,
            R.drawable.ms_settings,
        )
        val row = object : LinearLayout(host) {
            private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = palette.active }
            private val inset = host.dp(MATERIAL_INDICATOR_INSET_DP).toFloat()

            override fun onDraw(canvas: Canvas) {
                super.onDraw(canvas)
                var center = 0f
                var stretch = 0f
                for (i in emphasis.indices) {
                    val child = getChildAt(i)
                    center += (child.left + child.right) * .5f * emphasis[i]
                    stretch += emphasis[i] * (1f - emphasis[i])
                }
                val unit = (width - paddingLeft - paddingRight) / (childCount - 1 + MATERIAL_ACTIVE_WEIGHT)
                val half = unit * (MATERIAL_ACTIVE_WEIGHT * .5f + stretch * .48f) - inset
                val radius = host.dp(16) + stretch * host.dp(14)
                canvas.drawRoundRect(center - half, inset, center + half, height - inset, radius, radius, paint)
            }
        }.apply {
            setWillNotDraw(false)
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER
            setPadding(host.dp(MATERIAL_ROW_PADDING_DP), 0, host.dp(MATERIAL_ROW_PADDING_DP), 0)
            background = roundedBackground(palette.capsule, MATERIAL_CAPSULE_RADIUS_DP)
            clipChildren = false
            clipToPadding = false
        }
        materialRow = row

        labels.forEachIndexed { index, label ->
            val indicator = View(host).apply {
                background = roundedBackground(palette.inactive, MATERIAL_INDICATOR_RADIUS_DP)
            }
            val icon = ImageView(host).apply {
                setImageResource(icons[index])
                scaleType = ImageView.ScaleType.FIT_CENTER
                importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
            }
            val item = FrameLayout(host).apply {
                isClickable = true
                isFocusable = true
                contentDescription = label
                importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_YES
                addView(indicator, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT).apply {
                    setMargins(host.dp(MATERIAL_INDICATOR_INSET_DP), host.dp(MATERIAL_INDICATOR_INSET_DP), host.dp(MATERIAL_INDICATOR_INSET_DP), host.dp(MATERIAL_INDICATOR_INSET_DP))
                })
                addView(icon, LayoutParams(host.dp(MATERIAL_ICON_DP), host.dp(MATERIAL_ICON_DP), Gravity.CENTER))
            }
            item.setOnTouchListener { _, event ->
                when (event.actionMasked) {
                    MotionEvent.ACTION_DOWN -> animateMaterialPress(materialTabs[index], true)
                    MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> animateMaterialPress(materialTabs[index], false)
                }
                false
            }
            item.setOnClickListener {
                onSelect(index)
            }
            materialTabs += MaterialTab(item, indicator, icon)
            row.addView(item, LinearLayout.LayoutParams(0, LayoutParams.MATCH_PARENT, 1f))
        }

        val initial = initialPage.coerceIn(labels.indices)
        materialTabs.forEachIndexed { index, tab -> tab.item.isSelected = index == initial }
        applyMaterialLayout()
        row.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ ->
            applyMaterialLayout()
        }

        return FrameLayout(host).apply {
            clipChildren = false
            clipToPadding = false
            background = roundedBackground(palette.canvas, MATERIAL_CAPSULE_RADIUS_DP)
            addView(row, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT).apply {
                setMargins(host.dp(MATERIAL_CANVAS_INSET_DP), host.dp(MATERIAL_CANVAS_INSET_DP), host.dp(MATERIAL_CANVAS_INSET_DP), host.dp(MATERIAL_CANVAS_INSET_DP))
            })
        }
    }

    private fun applyMaterialLayout() {
        val row = materialRow ?: return
        val unit = (row.width - row.paddingLeft - row.paddingRight) /
            (materialTabs.size - 1 + MATERIAL_ACTIVE_WEIGHT)
        val inset = host.dp(MATERIAL_INDICATOR_INSET_DP * 2)
        val circle = host.dp(MATERIAL_CIRCLE_DP).toFloat()
        row.invalidate()
        materialTabs.forEachIndexed { index, tab ->
            val weight = 1f + emphasis[index] * (MATERIAL_ACTIVE_WEIGHT - 1f)
            val params = tab.item.layoutParams as LinearLayout.LayoutParams
            if (params.weight != weight) {
                params.weight = weight
                tab.item.requestLayout()
            }
            val active = emphasis[index]
            tab.indicator.scaleX = (circle / (unit * weight - inset).coerceAtLeast(1f)).coerceAtMost(1f)
            tab.indicator.scaleY = (circle / (row.height - inset).coerceAtLeast(1)).coerceAtMost(1f)
            tab.indicator.alpha = (1f - active * 2f).coerceIn(0f, 1f)
            val coverage = ((active - .18f) / .32f).coerceIn(0f, 1f)
            tab.icon.setColorFilter(evaluator.evaluate(coverage, palette.iconInactive, palette.iconActive) as Int)
        }
    }

    private fun materialPalette() = if (DeyttUi.materialDark) {
        MaterialPalette(
            canvas = Color.rgb(21, 19, 29),
            capsule = Color.rgb(39, 35, 47),
            inactive = Color.rgb(57, 52, 66),
            active = Color.rgb(207, 188, 255),
            iconInactive = Color.rgb(190, 181, 207),
            iconActive = Color.rgb(53, 35, 87),
        )
    } else {
        MaterialPalette(
            canvas = Color.rgb(244, 239, 250),
            capsule = Color.WHITE,
            inactive = Color.rgb(244, 239, 250),
            active = Color.rgb(101, 80, 150),
            iconInactive = Color.rgb(159, 148, 180),
            iconActive = Color.WHITE,
        )
    }

    private fun animateMaterialPress(tab: MaterialTab, pressed: Boolean) {
        tab.icon.animate().cancel()
        if (!with(DeyttUi) { host.motionAllowed() }) {
            tab.icon.scaleX = 1f
            tab.icon.scaleY = 1f
            tab.icon.alpha = 1f
            return
        }

        if (pressed) {
            tab.icon.animate().scaleX(MATERIAL_PRESS_SCALE).scaleY(MATERIAL_PRESS_SCALE)
                .alpha(MATERIAL_PRESS_ALPHA).setDuration(MATERIAL_PRESS_DOWN_MS).start()
        } else {
            tab.icon.animate().scaleX(1f).scaleY(1f).alpha(1f)
                .setDuration(MATERIAL_PRESS_UP_MS)
                .setInterpolator(DeyttUi.appleSpring)
                .start()
        }
    }

    private fun roundedBackground(color: Int, radiusDp: Int) = GradientDrawable().apply {
        shape = GradientDrawable.RECTANGLE
        cornerRadius = host.dp(radiusDp).toFloat()
        setColor(color)
    }

    private fun createSignalNavigation(initialPage: Int): View {
        val row = LinearLayout(host).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER
            setBackgroundColor(SIGNAL_PANEL)
        }

        val icons = intArrayOf(
            R.drawable.ms_home,
            R.drawable.ms_public,
            R.drawable.ms_person,
            R.drawable.ms_settings,
        )
        labels.forEachIndexed { index, label ->
            val icon = ImageView(host).apply {
                setImageResource(icons[index])
                scaleType = ImageView.ScaleType.FIT_CENTER
                importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
            }
            val caption = host.mono(label, SIGNAL_LABEL_SP, DeyttUi.MUTED, 600).apply {
                gravity = Gravity.CENTER
                maxLines = 1
                ellipsize = android.text.TextUtils.TruncateAt.END
                includeFontPadding = false
                importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
            }
            val stack = LinearLayout(host).apply {
                orientation = LinearLayout.VERTICAL
                gravity = Gravity.CENTER
                setPadding(host.dp(2), host.dp(5), host.dp(2), host.dp(3))
                addView(icon, LinearLayout.LayoutParams(host.dp(SIGNAL_ICON_DP), host.dp(SIGNAL_ICON_DP)))
                addView(caption, LinearLayout.LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT).apply {
                    topMargin = host.dp(3)
                })
            }
            val item = FrameLayout(host).apply {
                isClickable = true
                isFocusable = true
                foreground = RippleDrawable(SIGNAL_RIPPLE, null, null)
                contentDescription = label
                importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_YES
                addView(stack, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
            }
            val indicator = View(host).apply { setBackgroundColor(DeyttUi.ACTIVE) }
            item.addView(indicator, LayoutParams(LayoutParams.MATCH_PARENT, host.dp(SIGNAL_INDICATOR_DP), Gravity.TOP))
            item.setOnClickListener {
                setSignalSelection(index)
                onSelect(index)
            }
            signalTabs += SignalTab(item, icon, caption, indicator)
            row.addView(item, LinearLayout.LayoutParams(0, LayoutParams.MATCH_PARENT, 1f))
        }

        val panel = FrameLayout(host).apply {
            setBackgroundColor(SIGNAL_PANEL)
            addView(row, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
            addView(View(host).apply { setBackgroundColor(SIGNAL_EDGE) }, LayoutParams(LayoutParams.MATCH_PARENT, host.dp(1), Gravity.TOP))
        }
        setSignalSelection(initialPage.coerceIn(labels.indices))
        return panel
    }

    private fun setSignalSelection(position: Int) {
        signalTabs.forEachIndexed { index, tab ->
            val selected = index == position
            tab.item.isSelected = selected
            tab.item.background = ColorDrawable(if (selected) SIGNAL_SELECTED_PANEL else SIGNAL_PANEL)
            val tint = ColorStateList.valueOf(if (selected) DeyttUi.ACTIVE else DeyttUi.MUTED)
            tab.icon.imageTintList = tint
            tab.label.setTextColor(tint)
            tab.indicator.visibility = if (selected) View.VISIBLE else View.INVISIBLE
        }
    }

    private data class SignalTab(
        val item: FrameLayout,
        val icon: ImageView,
        val label: TextView,
        val indicator: View,
    )

    private data class MaterialTab(
        val item: FrameLayout,
        val indicator: View,
        val icon: ImageView,
    )

    private data class MaterialPalette(
        val canvas: Int,
        val capsule: Int,
        val inactive: Int,
        val active: Int,
        val iconInactive: Int,
        val iconActive: Int,
    )

    private companion object {
        const val MATERIAL_HEIGHT_DP = 68
        const val MATERIAL_ICON_DP = 20
        const val MATERIAL_ROW_PADDING_DP = 6
        const val MATERIAL_CANVAS_INSET_DP = 5
        const val MATERIAL_INDICATOR_INSET_DP = 4
        const val MATERIAL_CIRCLE_DP = 36
        const val MATERIAL_CAPSULE_RADIUS_DP = 34
        const val MATERIAL_INDICATOR_RADIUS_DP = 30
        const val MATERIAL_ACTIVE_WEIGHT = 1.55f
        const val MATERIAL_PRESS_DOWN_MS = 90L
        const val MATERIAL_PRESS_UP_MS = 220L
        const val MATERIAL_PRESS_SCALE = 0.9f
        const val MATERIAL_PRESS_ALPHA = 0.82f
        const val SIGNAL_HEIGHT_DP = 64
        const val SIGNAL_ICON_DP = 18
        const val SIGNAL_INDICATOR_DP = 2
        const val SIGNAL_LABEL_SP = 11f

        val SIGNAL_PANEL = Color.rgb(8, 10, 8)
        val SIGNAL_SELECTED_PANEL = Color.rgb(14, 20, 13)
        val SIGNAL_EDGE = Color.rgb(36, 44, 35)
        val SIGNAL_RIPPLE = ColorStateList.valueOf(0x30FFFFFF)
    }
}
