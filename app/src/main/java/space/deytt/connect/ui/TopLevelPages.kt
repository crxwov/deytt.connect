package space.deytt.connect

import android.content.Intent
import android.content.res.ColorStateList
import android.graphics.Canvas
import android.graphics.Color
import android.net.Uri
import android.provider.Settings
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Switch
import android.widget.TextView
import androidx.recyclerview.widget.RecyclerView
import java.text.DateFormat
import java.util.Date
import java.util.Locale
import space.deytt.connect.AppLanguage.uiCopy
import space.deytt.connect.DeyttUi.LINE
import space.deytt.connect.DeyttUi.MUTED
import space.deytt.connect.DeyttUi.SKY
import space.deytt.connect.DeyttUi.SURFACE_2
import space.deytt.connect.DeyttUi.TEXT
import space.deytt.connect.DeyttUi.button
import space.deytt.connect.DeyttUi.dp
import space.deytt.connect.DeyttUi.cardSurface
import space.deytt.connect.DeyttUi.header
import space.deytt.connect.DeyttUi.row
import space.deytt.connect.DeyttUi.rounded
import space.deytt.connect.DeyttUi.ripple
import space.deytt.connect.DeyttUi.screen
import space.deytt.connect.DeyttUi.sectionLabel
import space.deytt.connect.DeyttUi.spacer
import space.deytt.connect.DeyttUi.text

internal object PageMotion {
    fun depth(position: Float): Float {
        val t = kotlin.math.abs(position).coerceIn(0f, 1f)
        return t * t * (3f - 2f * t)
    }

    fun edge(top: Int, bottom: Int, viewport: Int, distance: Int): Float = when {
        bottom < distance -> -depth(1f - bottom.toFloat() / distance)
        top > viewport - distance -> depth(1f - (viewport - top).toFloat() / distance)
        else -> 0f
    }
}

internal class TopLevelViewPagerAdapter(
    private val shouldDeferRouteRefresh: () -> Boolean = { false },
    private val createPage: (Int) -> View,
) : RecyclerView.Adapter<TopLevelViewPagerAdapter.PageHolder>() {
    private val pages = arrayOfNulls<View>(PAGE_COUNT)
    private val routeRefreshGate = RoutePageRefreshGate()

    override fun getItemCount(): Int = PAGE_COUNT

    override fun getItemViewType(position: Int): Int = position

    override fun onCreateViewHolder(parent: ViewGroup, viewType: Int): PageHolder =
        PageHolder(FrameLayout(parent.context).apply {
            layoutParams = ViewGroup.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT,
            )
        })

    override fun onBindViewHolder(holder: PageHolder, position: Int) {
        val page = pages[position] ?: createPage(position).also { pages[position] = it }
        if (page.parent !== holder.container) {
            (page.parent as? ViewGroup)?.removeView(page)
            holder.container.removeAllViews()
            holder.container.addView(
                page,
                FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    ViewGroup.LayoutParams.MATCH_PARENT,
                ),
            )
        }
    }

    override fun onViewRecycled(holder: PageHolder) {
        holder.container.removeAllViews()
        super.onViewRecycled(holder)
    }

    fun cachedPages(): List<Pair<Int, View>> = pages.mapIndexedNotNull { index, view ->
        view?.let { index to it }
    }

    fun refresh(position: Int) {
        if (position !in pages.indices) return
        if (position == ROUTE_PAGE && !routeRefreshGate.request(shouldDeferRouteRefresh())) return
        refreshNow(position)
    }

    fun flushDeferredRouteRefresh() {
        if (routeRefreshGate.takeIfReady(shouldDeferRouteRefresh())) refreshNow(ROUTE_PAGE)
    }

    private fun refreshNow(position: Int) {
        pages[position]?.let { oldView ->
            val parent = oldView.parent as? ViewGroup
            val newView = createPage(position)
            pages[position] = newView
            parent?.let {
                val index = it.indexOfChild(oldView)
                it.removeView(oldView)
                it.addView(newView, index)
            }
        }
    }

    class PageHolder(val container: FrameLayout) : RecyclerView.ViewHolder(container)

    companion object {
        const val PAGE_COUNT = 4
        const val ROUTE_PAGE = 1
        const val PROFILE_PAGE = 2
        const val SETTINGS_PAGE = 3
    }
}

internal class RoutePageRefreshGate {
    internal var pending = false

    internal fun request(shouldDefer: Boolean): Boolean = if (shouldDefer) {
        pending = true
        false
    } else {
        pending = false
        true
    }

    internal fun takeIfReady(shouldDefer: Boolean): Boolean = if (pending && !shouldDefer) {
        pending = false
        true
    } else false

}

internal class PrimaryPages(
    private val host: MainActivity,
    private val onRouteDiagnosticsIdle: () -> Unit = {},
) {
    private val expandedCountryCodes = mutableSetOf<String>()
    private var routeScrollY = 0

    private fun copy(ru: String, en: String): String =
        if (AppLanguage.current(host) == AppLanguage.EN) en else ru

    private val routeProbePresenter = RouteProbePresenter(host, ::copy, onRouteDiagnosticsIdle)
    private val routePageView = RoutePageView(host, ::copy, routeProbePresenter)
    fun updateRouteMotion() = routePageView.updateScrollMotion?.invoke()
    private val splitTunnelingSheet = SplitTunnelingSheet(host, ::copy)
    private val telegramPairingSheet = TelegramPairingSheet(host, ::copy)
    private val inAppUpdateFlow = InAppUpdateFlow(host, ::copy, ::openUrl)
    private val profileFlows = ProfileFlows(
        host,
        telegramPairingSheet::showTelegramPairing,
        telegramPairingSheet::showLinkedTelegramAccount,
    )

    private var settingsTelegramIcon: ImageView? = null

    fun create(position: Int): View = when (position) {
        1 -> routePageView.build(expandedCountryCodes, { routeScrollY = it }, routeScrollY)
        2 -> profileFlows.page()
        else -> settingsPage()
    }

    fun createUpdateBanner(): View = inAppUpdateFlow.createUpdateBanner()

    fun updateTelegramAvatar(avatar: android.graphics.Bitmap?) {
        settingsTelegramIcon?.apply {
            clipToOutline = true
            if (avatar != null) {
                setImageBitmap(avatar)
                imageTintList = null
                scaleType = ImageView.ScaleType.CENTER_CROP
                setPadding(0, 0, 0, 0)
            } else {
                setImageResource(if (TelegramSessionStore.read(host) != null) R.drawable.ic_user_round else R.drawable.ic_send)
                imageTintList = ColorStateList.valueOf(SKY)
                scaleType = ImageView.ScaleType.FIT_CENTER
                setPadding(host.dp(8), host.dp(8), host.dp(8), host.dp(8))
            }
        }
    }

    private fun settingsPage(): View {
        val compactRu = DeyttUi.style == InterfaceStyle.MATERIAL && AppLanguage.current(host) == AppLanguage.RU
        val root = host.screen(withBackdrop = true)
        root.addView(host.header("", "Настройки"))
        root.addView(spacer(12, host))
        root.addView(host.sectionLabel(copy("интерфейс и аккаунт", "interface and account")))
        val accountGroup = routeGroup()
        val styleTitle = copy(if (compactRu) "Стиль" else "Стиль интерфейса", "Interface style")
        val styleName = when (DeyttUi.style) {
            InterfaceStyle.CLASSIC -> copy("классика", "classic")
            InterfaceStyle.MATERIAL -> "material 3 expressive"
        }
        appendToGroup(accountGroup, host.row(styleTitle, styleName, "STYLE_ICON", "›").apply {
            setOnClickListener { host.showInterfaceStylePage() }
        })
        appendToGroup(accountGroup, host.row(
            copy("пройти настройку заново", "run setup again"),
            copy("точка на карте, стиль и подключение", "map point, style and connection"),
            "ROUTE_AUTO",
            "›",
        ).apply {
            setOnClickListener { host.startOnboardingReplay() }
        })
        appendToGroup(accountGroup, host.row(copy(if (compactRu) "Язык" else "Язык приложения", "App language"), AppLanguage.label(host), "LANGUAGE_ICON", "›").apply {
            setOnClickListener {
                val codes = listOf(AppLanguage.RU, AppLanguage.EN)
                AppDialog.Builder(host).setTitle(copy(if (compactRu) "Язык" else "Язык приложения", "App language"))
                    .setSingleChoiceItems(arrayOf("Русский", "English"), codes.indexOf(AppLanguage.current(host))) { dialog, index ->
                        dialog.dismiss()
                        if (codes[index] != AppLanguage.current(host)) {
                            AppLanguage.set(host, codes[index])
                            if (DeyttUi.style == InterfaceStyle.MATERIAL) {
                                host.applyInterfaceChangeInPlace(languageChanged = true)
                            } else host.recreate()
                        }
                    }.setNegativeButton(host.uiCopy("Отмена"), null).show()
            }
        })
        val linked = TelegramSessionStore.read(host) != null
        appendToGroup(accountGroup, host.row(
            if (linked && compactRu) "Telegram" else if (linked) copy("Telegram подключён", "Telegram connected") else copy("Войти через Telegram", "Sign in with Telegram"),
            if (linked) copy(if (compactRu) "управление аккаунтом" else "Управление аккаунтом", "Manage account") else copy("Подписка и устройства", "Subscription and devices"),
            if (linked) "ACCOUNT_ICON" else "TELEGRAM_ICON", "›", emphasis = linked,
            avatar = TelegramIdentityCache.avatar.takeIf { linked },
        ).apply {
            settingsTelegramIcon = getChildAt(0) as ImageView
            setOnClickListener {
                if (TelegramSessionStore.read(host) == null) telegramPairingSheet.showTelegramPairing()
                else telegramPairingSheet.showLinkedTelegramAccount()
            }
        })

        root.addView(accountGroup)
        root.addView(spacer(16, host))
        root.addView(host.sectionLabel(copy("подключение", "connection")))
        val connectionGroup = routeGroup()
        val splitStore = UserSplitTunnelStore(host)
        val splitTitle = copy("Раздельное туннелирование", "Split tunneling")
        fun splitTunnelSummary(): String {
            val count = splitStore.readDomains().size + splitStore.readPackages().size
            val only = splitStore.readMode() == UserSplitTunnelStore.MODE_VPN_ONLY
            if (compactRu) return when {
                count == 0 && !only -> "по правилам подписки"
                only -> "только через vpn · $count"
                else -> "без vpn · $count"
            }
            val mode = if (only) copy("VPN только для списка", "VPN only for list") else copy("обход VPN", "bypass VPN")
            val preset = splitStore.activePreset()
            val presetName = if (preset.id == "default") copy(preset.name, "Main") else preset.name
            return presetName + " · " + mode + " · " + count
        }
        val splitRow = host.row(
            splitTitle,
            splitTunnelSummary(), "SPLIT_ICON", "›",
        )
        val splitSummaryView = (splitRow.getChildAt(1) as? LinearLayout)?.getChildAt(1) as? TextView
        splitRow.setOnClickListener {
            splitTunnelingSheet.show {
                splitSummaryView?.text = splitTunnelSummary()
                splitRow.contentDescription = splitTitle + ". " + splitTunnelSummary()
            }
        }
        appendToGroup(connectionGroup, splitRow)
        val probeSeconds = RouteProxyProbe.QUICK_DOWNLOAD_MILLIS / 1_000
        val probeSummary = { if (compactRu) RouteProbePreferences.method(host).title else copy("HTTP ${RouteProbePreferences.method(host).title} · загрузка до $probeSeconds с", "HTTP ${RouteProbePreferences.method(host).title} · up to $probeSeconds s download") }
        appendToGroup(connectionGroup, host.row(copy(if (compactRu) "Метод проверки" else "Проверка маршрута", "Route check"), probeSummary(), "ROUTE_CHECK_ICON", "›").apply {
            val summary = (getChildAt(1) as? LinearLayout)?.getChildAt(1) as? TextView
            setOnClickListener {
                val methods = RouteProbeMethod.values()
                AppDialog.Builder(host).setTitle(copy("Метод проверки", "Check method"))
                    .setSingleChoiceItems(arrayOf(copy("HEAD · только заголовки", "HEAD · headers only"), copy("GET · с ответом", "GET · response body")), methods.indexOf(RouteProbePreferences.method(host))) { dialog, index ->
                        RouteProbePreferences.saveMethod(host, methods[index])
                        summary?.text = probeSummary()
                        contentDescription = copy(if (compactRu) "Метод проверки" else "Проверка маршрута", "Route check") + ". " + probeSummary()
                        dialog.dismiss()
                    }.setNegativeButton(host.uiCopy("Отмена"), null).show()
            }
        })
        val measureModeSummary = {
            val ping = RouteProbePreferences.measurePing(host)
            val speed = RouteProbePreferences.measureSpeed(host)
            if (DeyttUi.style == InterfaceStyle.MATERIAL) when {
                ping && speed -> copy("пинг и скорость", "ping and speed")
                ping -> copy("только пинг", "ping only")
                else -> copy("только скорость", "speed only")
            } else when {
                ping && speed -> copy("Пинг, скорость · главная всегда со скоростью", "Ping, speed · home always measures speed")
                ping -> copy("Только пинг · главная всегда со скоростью", "Ping only · home always measures speed")
                else -> copy("Только скорость · главная всегда со скоростью", "Speed only · home always measures speed")
            }
        }
        appendToGroup(connectionGroup, host.row(copy(if (compactRu) "Замеры" else "Замеры маршрутов", "Route measurements"), measureModeSummary(), "ROUTE_CHECK_ICON", "›").apply {
            val summary = (getChildAt(1) as? LinearLayout)?.getChildAt(1) as? TextView
            setOnClickListener {
                routeProbePresenter.showMeasurementModeDialog(cancelable = true) {
                    summary?.text = measureModeSummary()
                    contentDescription = copy(if (compactRu) "Замеры" else "Замеры маршрутов", "Route measurements") + ". " + measureModeSummary()
                }
            }
        })
        appendToGroup(connectionGroup, host.row(copy("Постоянный VPN", "Always-on VPN"), copy(if (compactRu) "Настройки Android" else "Системные настройки Android", "Android system settings"), "VPN_PERMISSION_ICON", "›").apply {
            setOnClickListener { runCatching { host.startActivity(Intent(Settings.ACTION_VPN_SETTINGS)) } }
        })
        appendToGroup(connectionGroup, host.row(copy("Бот DEYTT", "DEYTT bot"), copy(if (compactRu) "Telegram" else "Другие действия в Telegram", "More actions in Telegram"), "BOT_ICON", "›").apply {
            setOnClickListener { openUrl("https://t.me/deyttbot") }
        })
        root.addView(connectionGroup)

        root.addView(spacer(16, host))
        root.addView(host.sectionLabel(copy("вид и приватность", "appearance and privacy")))
        root.addView(LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(host.dp(15), host.dp(3), host.dp(15), host.dp(3))
            background = host.cardSurface(radius = 18f)
            clipToOutline = true
            addView(preferenceSwitch(
                copy("Регион на карте", "Region on the map"),
                copy("По IP через ipinfo.io · без GPS и сохранения координат", "IP lookup via ipinfo.io · no GPS or saved coordinates"),
                host.isNetworkLocationEnabled(), host::setNetworkLocationEnabled,
            ))
            addView(View(host).apply { setBackgroundColor(LINE) }, LinearLayout.LayoutParams(-1, host.dp(1)))
            addView(preferenceSwitch(
                copy("Меньше движения", "Reduce motion"), copy(if (compactRu) "" else "Отключить анимации фона и переходов", "Pause background and transition effects"),
                host.isReducedMotionEnabled(), host::setReducedMotionEnabled,
            ))
            addView(View(host).apply { setBackgroundColor(LINE) }, LinearLayout.LayoutParams(-1, host.dp(1)))
            addView(preferenceSwitch(
                copy("deytty на главной", "deytty on home"), copy(if (compactRu) "" else "Показывать маскота на главном экране", "Show mascot on home screen"),
                host.isDaytiEnabled(), host::setDaytiEnabled,
            ))
        })

        val experimental = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
            addView(spacer(16, host))
            addView(host.sectionLabel(copy("экспериментальные настройки", "experimental settings")))
            val group = routeGroup()
            val title = copy("своя точка на карте", "custom map point")
            fun pointSummary() = host.customMapPoint()?.city ?: copy("автоматически", "automatic")
            appendToGroup(group, host.row(title, pointSummary(), "ROUTE_CHECK_ICON", "›").apply {
                val summary = (getChildAt(1) as? LinearLayout)?.getChildAt(1) as? TextView
                setOnClickListener {
                    showCitySearch {
                        summary?.text = pointSummary()
                        contentDescription = "$title. ${pointSummary()}"
                    }
                }
            })
            addView(group)
        }

        root.addView(spacer(16, host))
        root.addView(host.sectionLabel(copy("обновления", "updates")))
        root.addView(LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(host.dp(16), host.dp(13), host.dp(16), host.dp(13))
            background = host.cardSurface(radius = 18f)
            clipToOutline = true
            addView(host.text("deytt./connect · ${BuildConfig.VERSION_NAME}", 13f, TEXT, android.graphics.Typeface.BOLD).apply {
                var versionTaps = 0
                setOnClickListener {
                    if (++versionTaps == 7) {
                        experimental.visibility = View.VISIBLE
                        experimental.announceForAccessibility(copy("экспериментальные настройки", "experimental settings"))
                    }
                }
            })
            val updateStatus = host.text(inAppUpdateFlow.updateStatusText, 11f, MUTED).apply { setPadding(0, host.dp(5), 0, host.dp(10)) }
            addView(updateStatus)
            val updateButton = host.button(copy("Проверить обновления", "Check for updates"), secondary = true).apply {
                setOnClickListener { inAppUpdateFlow.updateAction() }
            }
            addView(updateButton, LinearLayout.LayoutParams(-1, host.dp(46)))
            inAppUpdateFlow.bindSettingsViews(updateStatus, updateButton)
        })
        root.addView(experimental)
        root.addView(spacer(18, host))
        return ScrollView(host).apply {
            isFillViewport = true
            isVerticalScrollBarEnabled = false
            clipToPadding = false
            overScrollMode = View.OVER_SCROLL_NEVER
            addView(root)
        }
    }

    private fun showCitySearch(onChanged: () -> Unit) {
        val title = copy("своя точка на карте", "custom map point")
        val cityLabel = copy("город или город и страна", "city or city and country")
        val input = EditText(host).apply {
            setSingleLine()
            setTextColor(TEXT)
            setHintTextColor(MUTED)
            hint = cityLabel
            filters = arrayOf(android.text.InputFilter.LengthFilter(100))
        }
        val status = host.text("", 12f, MUTED).apply {
            accessibilityLiveRegion = View.ACCESSIBILITY_LIVE_REGION_POLITE
        }
        val results = LinearLayout(host).apply { orientation = LinearLayout.VERTICAL }
        val search = host.button(copy("найти город", "find city"), secondary = true)
        val form = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            addView(host.text(copy("меняет только точку на карте", "only changes the point on the map"), 12f, MUTED))
            addView(input)
            addView(search)
            addView(status)
            addView(results)
            addView(host.text("Photon · © OpenStreetMap", 11f, MUTED))
        }
        val dialog = AppDialog.Builder(host).setTitle(title)
            .setView(ScrollView(host).apply { addView(form) })
            .setNegativeButton(copy("закрыть", "close"), null)
            .setNeutralButton(copy("автоматически", "automatic")) { _, _ ->
                host.setCustomMapPoint(null)
                onChanged()
            }
            .show()

        val submit = View.OnClickListener {
            val query = input.text.toString().trim()
            if (query.length < 2) {
                input.error = copy("введите хотя бы две буквы", "enter at least two letters")
                return@OnClickListener
            }
            results.removeAllViews()
            search.isEnabled = false
            status.text = copy("поиск…", "searching…")
            val language = AppLanguage.current(host)
            Thread {
                val response = runCatching { CitySearch.find(query, language) }
                host.runOnUiThread {
                    if (!dialog.isShowing || host.isFinishing || host.isDestroyed) return@runOnUiThread
                    search.isEnabled = true
                    status.text = response.fold(
                        { if (it.isEmpty()) copy("город не найден. уточните название или страну", "city not found. refine the name or country") else "" },
                        { copy("поиск недоступен. попробуйте ещё раз", "search unavailable. try again") },
                    )
                    response.getOrNull()?.forEach { point ->
                        val label = listOf(point.city, point.region, point.countryCode).filter(String::isNotBlank).distinct().joinToString(" · ")
                        results.addView(host.button(label, secondary = true).apply {
                            setOnClickListener {
                                host.setCustomMapPoint(point)
                                onChanged()
                                dialog.dismiss()
                            }
                        })
                    }
                }
            }.start()
        }
        search.setOnClickListener(submit)
        input.imeOptions = android.view.inputmethod.EditorInfo.IME_ACTION_SEARCH
        input.setOnEditorActionListener { _, action, _ ->
            if (action != android.view.inputmethod.EditorInfo.IME_ACTION_SEARCH || !search.isEnabled) false
            else { search.performClick(); true }
        }
    }

    private fun preferenceSwitch(
        title: String,
        description: String,
        checked: Boolean,
        onChanged: (Boolean) -> Unit,
    ): View = LinearLayout(host).apply {
        orientation = LinearLayout.HORIZONTAL
        gravity = Gravity.CENTER_VERTICAL
        setPadding(host.dp(12), host.dp(10), host.dp(12), host.dp(10))
        val textContainer = LinearLayout(host).apply {
            orientation = LinearLayout.VERTICAL
            addView(host.text(title, 14f, TEXT, android.graphics.Typeface.BOLD))
            if (description.isNotBlank()) addView(host.text(description, 12f, MUTED).apply {
                setPadding(0, host.dp(4), host.dp(8), 0)
            })
        }
        val toggle = if (DeyttUi.style == InterfaceStyle.MATERIAL) {
            com.google.android.material.materialswitch.MaterialSwitch(
                android.view.ContextThemeWrapper(host, DeyttUi.materialTheme)
            )
        } else Switch(host)
        toggle.apply {
            isChecked = checked
            contentDescription = if (description.isBlank()) host.uiCopy(title) else host.uiCopy(title) + ". " + host.uiCopy(description)
            if (this is Switch) {
                val states = arrayOf(intArrayOf(android.R.attr.state_checked), intArrayOf())
                thumbTintList = ColorStateList(states, intArrayOf(DeyttUi.ACTIVE, DeyttUi.MUTED))
                trackTintList = ColorStateList(states, intArrayOf(0xFF777777.toInt(), DeyttUi.LINE))
            }
            setOnCheckedChangeListener { _, isChecked -> onChanged(isChecked) }
        }
        addView(textContainer, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        addView(toggle, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT))
        minimumHeight = host.dp(56)
        foreground = host.ripple(DeyttUi.CONTROL_RADIUS)
        isClickable = true
        isFocusable = false
        setOnClickListener { toggle.isChecked = !toggle.isChecked }
    }

    private fun openUrl(url: String) {
        runCatching {
            val uri = Uri.parse(url)
            if (uri.scheme?.lowercase() !in setOf("https", "tg")) return
            host.startActivity(Intent(Intent.ACTION_VIEW, uri))
        }
    }

    private fun routeGroup() = routePageView.routeGroup()

    private fun appendToGroup(group: LinearLayout, item: View) {
        if (item is LinearLayout && item.getChildAt(0) !== settingsTelegramIcon) host.bindExpressiveIcon(item)
        routePageView.appendToGroup(group, item)
    }

    fun onRouteProbeEvent(event: Intent) = routeProbePresenter.onRouteProbeEvent(event)

    fun ensureMeasurementModeChosen() { routeProbePresenter.ensureMeasurementModeChosen() }

    fun startForegroundUpdates() {
        routeProbePresenter.startForegroundDiagnostics()
        inAppUpdateFlow.startForegroundUpdates()
        profileFlows.resumeForegroundPolling()
    }

    fun hasActiveRouteDiagnostics(): Boolean = routeProbePresenter.hasActiveRouteDiagnostics()

    fun stopForegroundUpdates() {
        routeProbePresenter.stopForegroundDiagnostics()
        inAppUpdateFlow.stopForegroundUpdates()
        profileFlows.pauseForegroundPolling()
    }

    fun cancelRouteDiagnosticsForSelection() = routeProbePresenter.cancelRouteDiagnosticsForSelection()

    fun close() {
        routeProbePresenter.close()
        inAppUpdateFlow.close()
        telegramPairingSheet.close()
        profileFlows.close()
    }
}
