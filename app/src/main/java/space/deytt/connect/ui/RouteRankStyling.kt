package space.deytt.connect

import android.graphics.Color
import android.graphics.drawable.ColorDrawable
import android.graphics.drawable.Drawable
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.InsetDrawable
import android.view.View
import android.widget.TextView
import java.util.Locale
import space.deytt.connect.DeyttUi.CORAL
import space.deytt.connect.DeyttUi.MINT
import space.deytt.connect.DeyttUi.MUTED
import space.deytt.connect.DeyttUi.dp

internal data class ProbeRouteRow(
    val route: DeyttRoute,
    val status: TextView,
    val progress: InlineMetricProgress,
    val surface: View,
)

internal data class CountryProbeState(
    val code: String,
    val routes: List<DeyttRoute>,
    val rows: Map<String, ProbeRouteRow>,
    val summary: TextView,
    val summaryProgress: InlineMetricProgress,
    val samples: MutableMap<String, RouteProbeSample> = mutableMapOf(),
    val pingTraces: MutableMap<String, MutableList<Long>> = mutableMapOf(),
    val errors: MutableMap<String, String> = mutableMapOf(),
    val routeConfigurationKeys: MutableMap<String, String> = mutableMapOf(),
    var pingCheckEnabled: Boolean = true,
    var speedCheckEnabled: Boolean = false,
    var selectionAtStart: String? = null,
    var cancelled: Boolean = false,
    var isChecking: Boolean = false,
)

internal class RouteRankStyling(
    private val host: MainActivity,
    private val copy: (String, String) -> String,
) {
    fun sampleLabel(
        sample: RouteProbeSample,
        isBest: Boolean = false,
        isWorst: Boolean = false,
        showPing: Boolean = true,
        showSpeed: Boolean = true,
    ): String {
        val parts = mutableListOf<String>()
        if (showPing) {
            parts += copy("Отклик: ", "Response: ") + (sample.latencyMillis?.let(::formatLatency) ?: "—")
        }
        if (showSpeed) {
            parts += copy("Скорость: ", "Speed: ") + (sample.downloadBytesPerSecond?.takeIf { it > 0L }?.let(::formatSpeed) ?: "—")
        }
        if (parts.isEmpty()) {
            parts += copy("Отклик: ", "Response: ") + (sample.latencyMillis?.let(::formatLatency) ?: "—")
        }
        return parts.joinToString(" · ") + when {
            isBest -> copy(" · лучший выбор", " · best choice")
            isWorst && showPing -> copy(" · худший отклик", " · slowest response")
            isWorst -> copy(" · медленнее", " · slower")
            else -> ""
        }
    }

    fun applyRankBackground(view: android.view.View, grade: RouteGrade, selected: Boolean) {
        val left = view.paddingLeft
        val top = view.paddingTop
        val right = view.paddingRight
        val bottom = view.paddingBottom
        view.background = routeRankBackground(grade, selected)
        view.setPadding(left, top, right, bottom)
    }

    fun clearRankBackground(view: android.view.View) {
        val left = view.paddingLeft
        val top = view.paddingTop
        val right = view.paddingRight
        val bottom = view.paddingBottom
        view.background = ColorDrawable(Color.TRANSPARENT)
        view.setPadding(left, top, right, bottom)
    }

    fun routeRankBackground(grade: RouteGrade, selected: Boolean): Drawable {
        if (DeyttUi.style == InterfaceStyle.MATERIAL) return materialRankBackground(grade, selected)

        val cornerRadius = host.dp(14).toFloat()
        val insetH = host.dp(6)
        val insetV = host.dp(2)

        val gd = GradientDrawable().apply {
            shape = GradientDrawable.RECTANGLE
            this.cornerRadius = cornerRadius
        }

        when {
            selected && grade == RouteGrade.GOOD -> {
                gd.setColor(0x3010B981.toInt())
                gd.setStroke(host.dp(1), 0x9534D399.toInt())
                return InsetDrawable(gd, insetH, insetV, insetH, insetV)
            }
            selected && grade == RouteGrade.POOR -> {
                gd.setColor(0x28EF4444.toInt())
                gd.setStroke(host.dp(1), 0x90F87171.toInt())
                return InsetDrawable(gd, insetH, insetV, insetH, insetV)
            }
            selected -> {
                gd.setColor(0x283B82F6.toInt())
                gd.setStroke(host.dp(1), 0x8060A5FA.toInt())
                return InsetDrawable(gd, insetH, insetV, insetH, insetV)
            }
            grade == RouteGrade.GOOD -> {
                gd.setColor(0x2010B981.toInt())
                gd.setStroke(host.dp(1), 0x6034D399.toInt())
                return InsetDrawable(gd, insetH, insetV, insetH, insetV)
            }
            grade == RouteGrade.POOR -> {
                gd.setColor(0x1CEF4444.toInt())
                gd.setStroke(host.dp(1), 0x50F87171.toInt())
                return InsetDrawable(gd, insetH, insetV, insetH, insetV)
            }
            else -> return ColorDrawable(Color.TRANSPARENT)
        }
    }

    private fun materialRankBackground(grade: RouteGrade, selected: Boolean): Drawable {
        val fill = when {
            selected && grade == RouteGrade.GOOD -> withAlpha(DeyttUi.MINT, if (DeyttUi.materialDark) 58 else 35)
            selected && grade == RouteGrade.POOR -> withAlpha(DeyttUi.CORAL, if (DeyttUi.materialDark) 58 else 35)
            selected -> DeyttUi.SELECTED
            grade == RouteGrade.GOOD -> withAlpha(DeyttUi.MINT, if (DeyttUi.materialDark) 38 else 22)
            grade == RouteGrade.POOR -> withAlpha(DeyttUi.CORAL, if (DeyttUi.materialDark) 38 else 22)
            else -> return ColorDrawable(Color.TRANSPARENT)
        }
        val strokeColor = when (grade) {
            RouteGrade.GOOD -> DeyttUi.MINT
            RouteGrade.POOR -> DeyttUi.CORAL
            else -> DeyttUi.ACTIVE
        }
        val background = GradientDrawable().apply {
            shape = GradientDrawable.RECTANGLE
            cornerRadius = host.dp(12).toFloat()
            setColor(fill)
            setStroke(host.dp(1), withAlpha(strokeColor, if (selected) 190 else 105))
        }
        val insetHorizontal = host.dp(2)
        val insetVertical = host.dp(1)
        return InsetDrawable(background, insetHorizontal, insetVertical, insetHorizontal, insetVertical)
    }

    private fun withAlpha(color: Int, alpha: Int): Int =
        Color.argb(alpha, Color.red(color), Color.green(color), Color.blue(color))

    fun cachedLatencySummary(samples: List<RouteProbeSample>): String? =
        RouteProbeStatistics.latencySummary(samples.mapNotNull { it.latencyMillis })?.let(::latencySummaryLabel)

    private fun latencySummaryLabel(summary: RouteLatencySummary): String =
        if (AppLanguage.current(host) == AppLanguage.EN) {
            "Response · best ${summary.bestMillis} · avg ${summary.averageMillis} · worst ${summary.worstMillis} ms"
        } else {
            "Отклик · лучший ${summary.bestMillis} · средний ${summary.averageMillis} · худший ${summary.worstMillis} мс"
        }

    fun updateCountryLatencySummary(country: CountryProbeState) {
        val summary = RouteProbeStatistics.latencySummary(country.samples.values.mapNotNull { it.latencyMillis })
        val summaryLabel = summary?.let(::latencySummaryLabel)
        country.summary.text = when {
            country.isChecking && summaryLabel != null -> summaryLabel + copy(" · проверка идёт", " · check in progress")
            country.isChecking -> copy("Отклик: — · проверяем маршруты", "Response: — · checking routes")
            summaryLabel != null -> summaryLabel + copy(" · готово", " · complete")
            country.cancelled -> copy("Проверка отменена · откройте страну снова", "Check cancelled · reopen the country")
            else -> copy("Нет результата · откройте страну для повтора", "No result · reopen the country to retry")
        }
        country.summary.contentDescription = country.summary.text
        country.summaryProgress.setLoading(country.isChecking)
    }

    fun applyCountryRanking(country: CountryProbeState, selectedRouteId: String) {
        val showPing = country.pingCheckEnabled
        val showSpeed = country.speedCheckEnabled
        val samples = country.samples.values.toList()
        val measured = if (!showPing && showSpeed) {
            samples.filter { (it.downloadBytesPerSecond ?: 0L) > 0L }
        } else {
            samples.filter { it.latencyMillis?.let(RouteProbeStatistics::isValidLatencyMillis) == true }
        }

        val bestRouteId: String? = when {
            measured.isEmpty() -> null
            measured.size == 1 -> measured.first().routeId
            !showPing && showSpeed -> measured.maxByOrNull { it.downloadBytesPerSecond ?: 0L }?.routeId
            else -> {
                RouteProbeScoring.bestRouteId(samples)
                    ?: measured.minByOrNull { it.latencyMillis!! }?.routeId
            }
        }

        val worstRouteId: String? = when {
            measured.size < 2 -> null
            !showPing && showSpeed -> measured.filter { it.routeId != bestRouteId }
                .minByOrNull { it.downloadBytesPerSecond ?: Long.MAX_VALUE }?.routeId
            else -> {
                val completeWorst = RouteProbeScoring.worstRouteId(samples)
                if (completeWorst != null && completeWorst != bestRouteId) {
                    completeWorst
                } else {
                    val candidates = measured.filter { it.routeId != bestRouteId }
                    candidates.maxByOrNull { it.latencyMillis!! }?.routeId
                }
            }
        }

        val english = AppLanguage.current(host) == AppLanguage.EN

        country.rows.values.forEach { row ->
            if (row.route.engine == TunnelEngine.OPENFLUX) return@forEach
            if (row.progress.isLoading()) return@forEach

            val sample = country.samples[row.route.id]
            val hasError = country.errors[row.route.id] != null

            if (country.isChecking && sample == null && !hasError) {
                val isSelected = selectedRouteId == row.route.id
                if (isSelected) {
                    applyRankBackground(row.surface, RouteGrade.UNRATED, selected = true)
                } else {
                    clearRankBackground(row.surface)
                }
                return@forEach
            }

            val isBest = row.route.id == bestRouteId
            val isWorst = row.route.id == worstRouteId
            val hasValue = if (!showPing && showSpeed) (sample?.downloadBytesPerSecond ?: 0L) > 0L else sample?.latencyMillis != null
            val grade = when {
                isBest -> RouteGrade.GOOD
                isWorst -> RouteGrade.POOR
                hasValue -> RouteGrade.MEDIUM
                else -> RouteGrade.UNRATED
            }

            applyRankBackground(row.surface, grade, selectedRouteId == row.route.id)

            if (sample != null && hasValue) {
                val baseLabel = sampleLabel(sample, isBest = isBest, isWorst = isWorst, showPing = showPing, showSpeed = showSpeed)
                val speedReason = if (showSpeed && sample.downloadBytesPerSecond == null) {
                    country.errors[row.route.id]?.let {
                        RouteProbePresentation.failureMessage(it, english)
                    }
                } else null
                row.status.text = if (speedReason != null) "$baseLabel · $speedReason" else baseLabel
                row.status.setTextColor(gradeColor(grade))
                row.status.setTypeface(null, if (isBest || isWorst) android.graphics.Typeface.BOLD else android.graphics.Typeface.NORMAL)
            } else {
                val reason = country.errors[row.route.id]?.let {
                    RouteProbePresentation.failureMessage(it, english)
                } ?: copy("Нет ответа · нажмите для повтора", "No response · tap to retry")
                val empty = sampleLabel(RouteProbeSample(row.route.id, null, null), showPing = showPing, showSpeed = showSpeed)
                row.status.text = "$empty · $reason"
                row.status.setTextColor(DeyttUi.MUTED)
                row.status.setTypeface(null, android.graphics.Typeface.NORMAL)
            }
            row.status.contentDescription = row.status.text
        }
    }

    fun gradeColor(grade: RouteGrade): Int = when (grade) {
        RouteGrade.GOOD -> DeyttUi.MINT
        RouteGrade.MEDIUM -> DeyttUi.MUTED
        RouteGrade.POOR -> DeyttUi.CORAL
        RouteGrade.UNRATED -> DeyttUi.MUTED
    }

    fun formatLatency(milliseconds: Long): String =
        if (AppLanguage.current(host) == AppLanguage.EN) "$milliseconds\u00A0ms" else "$milliseconds\u00A0мс"

    fun formatSpeed(bytesPerSecond: Long): String =
        RouteProbePresentation.formatSpeed(bytesPerSecond, AppLanguage.current(host) == AppLanguage.EN)
}
