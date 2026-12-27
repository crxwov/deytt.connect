package space.deytt.connect

import android.app.Activity
import android.content.Context
import java.util.Locale

internal object AppLanguage {
    private const val PREFS = "profile_settings"
    private const val KEY = "app_language"
    const val RU = "ru"
    const val EN = "en"

    fun current(context: Context): String = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        .getString(KEY, null)
        ?.takeIf { it == RU || it == EN }
        ?: if (Locale.getDefault().language == EN) EN else RU

    fun countryName(context: Context, code: String): String =
        RouteCatalog.countryName(code, Locale.forLanguageTag(current(context)))

    fun label(context: Context): String = if (current(context) == EN) "english" else "русский"

    fun set(context: Context, language: String) {
        require(language == RU || language == EN)
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putString(KEY, language).apply()
    }

    fun text(context: Context, value: String): String = (if (current(context) == EN) english(value) else value).lowercase(Locale.ROOT)

    fun Activity.uiCopy(value: String): String = text(this, value)

    fun locationLabel(context: Context, value: String): String =
        (if (current(context) == EN) english(value) else russianLocation(value)).lowercase(Locale.ROOT)

    internal fun russianLocation(value: String): String = russianPlaces.entries
        .sortedByDescending { it.key.length }
        .fold(value) { result, (source, localized) -> result.replace(source, localized, ignoreCase = true) }

    private val russianPlaces = mapOf(
        "Republic of Bashkortostan" to "Республика Башкортостан",
        "Bashkortostan" to "Башкортостан",
        "Ufa" to "Уфа",
        "Amsterdam" to "Амстердам",
        "Frankfurt am Main" to "Франкфурт",
        "Frankfurt" to "Франкфурт",
        "Helsinki" to "Хельсинки",
        "Moscow Oblast" to "Московская область",
        "Moscow" to "Москва",
        "Saint Petersburg" to "Санкт-Петербург",
        "Leningrad Oblast" to "Ленинградская область",
        "Yekaterinburg" to "Екатеринбург",
        "Sverdlovsk Oblast" to "Свердловская область",
        "Nizhny Novgorod" to "Нижний Новгород",
        "Novosibirsk" to "Новосибирск",
        "Kazan" to "Казань",
        "Tatarstan" to "Татарстан",
        "Samara" to "Самара",
        "Rostov-on-Don" to "Ростов-на-Дону",
        "Chelyabinsk" to "Челябинск",
        "Krasnoyarsk" to "Красноярск",
        "Vladivostok" to "Владивосток",
        "Krasnodar" to "Краснодар",
        "Tyumen" to "Тюмень",
        "Omsk" to "Омск",
        "Perm" to "Пермь",
        "Voronezh" to "Воронеж",
        "Volgograd" to "Волгоград",
        "Saratov" to "Саратов",
    )

    private val additions by lazy {
        mapOf(
            "Изменить точку выхода?" to "Change exit?",
            "Текущее соединение завершится. После выбора подключитесь снова, чтобы применить новый маршрут." to "Your current connection will end. Connect again after selecting the new route.",
            "Оставить подключение" to "Keep connection",
            "Остановить и сменить" to "Stop and change",
            "Значок AmneziaWG" to "AmneziaWG icon",
            "Оригинальный знак AmneziaWG" to "AmneziaWG logo",
            "Введите код" to "Enter code",
            "Получить код" to "Get code",
            "Отправляем…" to "Sending…",
            "Проверяю, доступен ли вход через бота." to "Checking whether bot sign-in is available.",
            "Проверяем…" to "Checking…",
            "Подтверждаю аккаунт и загружаю доступные профили." to "Verifying the account and loading available profiles.",
            "Импортируйте подписку" to "Import your subscription",
            "Привяжите Telegram" to "Link Telegram",
            "Шаг 1 · Аккаунт" to "Step 1 · Account",
            "Шаг 2 · Код" to "Step 2 · Code",
            "Шаг 2 · Маршруты" to "Step 2 · Routes",
            "Имя пользователя Telegram" to "Telegram username",
            "Код подтверждения Telegram" to "Telegram verification code",
            "Ссылка на релиз не прошла проверку." to "The release link did not pass verification.",
            "Для проверки через выход требуется системное разрешение Android" to "Android system permission is required to check this exit",
            "Код отправлен в Telegram и действует 5 минут." to "The code was sent to Telegram and is valid for five minutes.",
            "Не удалось доставить код. Открой ./c ниже, чтобы получить его." to "Could not deliver the code. Open ./c below to retrieve it.",
            "Этого username пока нет в боте. Открой ./c ниже один раз." to "This username is not in the bot yet. Open ./c below once.",
            "Код отправлен в Telegram и действует 5 минут. Переключаться в бот не нужно." to "The code was sent to Telegram and is valid for five minutes. You do not need to switch to the bot.",
            "Не получилось доставить сообщение. Открой ./c ниже, чтобы получить код." to "Could not deliver the message. Open ./c below to retrieve the code.",
            "Этого аккаунта пока нет в боте. Открой ./c ниже один раз — код придёт в чат." to "This account is not in the bot yet. Open ./c below once and the code will arrive in the chat.",
            "Слишком часто. Подожди и попробуй ещё раз." to "Too many attempts. Wait and try again.",
            "Код неверный или истёк. Запроси новый." to "The code is incorrect or expired. Request a new one.",
            "Попытки закончились. Начни вход заново." to "The attempt limit was reached. Start sign-in again.",
            "Перенос приложения" to "Transfer installation",
            "Отправить в поддержку обращение с просьбой перенести deytt.connect на это устройство?" to "Send support a request to move deytt.connect to this device?",
            "Обратиться в поддержку" to "Contact support",
            "Отправить обращение" to "Send request",
            "Отправляем запрос в поддержку…" to "Sending the support request…",
            "Запрос отправлен. После переноса слота поддержкой нажмите «Повторить проверку»." to "Request sent. Tap Check again after support moves the slot.",
            "Повторить проверку" to "Check again",
            "Не удалось отправить обращение. Проверьте интернет и повторите попытку." to "Couldn't send the request. Check your connection and try again.",
            "Место для deytt.connect уже занято другим устройством. Обратитесь в поддержку, чтобы перенести приложение." to "The deytt.connect slot is already in use on another device. Contact support to move the installation.",
            "Маршрут через Россию и Германию" to "Route through Russia and Germany",
            "Путь от входа через транзит к выбранному выходу" to "Route from your location through the selected exit",
            "выходы · выбор · диагностика" to "LOCATIONS · PROTOCOLS",
            "Раскройте страну, чтобы проверить выходы. Выбор не запускает подключение." to "Open a country to compare its routes. Select a route, then connect.",
            "быстрый выбор" to "Quick select", "выбрать" to "select", "ТРАНЗИТ" to "VIA",
            "Задержка" to "Ping", "Задержка: —" to "Response: —", "Пинг" to "Ping", "Пинг: —" to "Response: —",
            "Скорость: —" to "Speed: —",
            "Скорость: проверить" to "Test speed",
            "Отклик" to "Response",
            "Скорость" to "Speed",
            "Обновить замер" to "Refresh measurement",
            "текущий тариф" to "Current plan",
            "устройств в тарифе" to "Devices included",
            "бессрочно" to "Lifetime",
            "активный доступ" to "Active access",
            "нет активной подписки" to "No active subscription",
            "трафик" to "Traffic",
            "активная подписка" to "Active subscription",
            "подписка не подключена" to "Subscription not connected",
            "подключите Telegram или ссылку подписки" to "Connect Telegram or subscription link",
            "всего передано" to "Total transferred",
            "Подписка обновлена" to "Subscription updated",
            "Подписка успешно обновлена" to "Subscription updated successfully",
            "Маршруты и ключи синхронизированы" to "Routes and keys synchronized",
            "Ошибка обновления подписки" to "Subscription update failed",
            "Обновляем подписку и маршруты…" to "Updating subscription and routes…",
            "Связываемся с сервером подписки…" to "Connecting to subscription server…",
            "Проверка протоколов и профилей…" to "Validating protocols and profiles…",
            "Синхронизация sing-box и AmneziaWG…" to "Synchronizing sing-box and AmneziaWG…",
            "Сохранение и сборка маршрутов…" to "Saving and assembling routes…",
            "Маршруты обновлены" to "Routes updated",
            "Активная подписка не найдена" to "Active subscription not found",
            "Подключите профиль или Telegram" to "Connect profile or Telegram",
            "Не удалось обновить" to "Failed to update",
            "Последний замер загрузки. Нажмите, чтобы проверить маршруты." to "Last download test. Tap to compare routes.",
            "Войти через Telegram" to "Sign in with Telegram",
            "Быстрый QUIC-маршрут" to "QUIC transport",
            "Ошибка соединения · повторить" to "Connection error · retry",
            "Ошибка соединения" to "Connection error",
            "Не удалось найти сервер. Проверьте сеть и повторите подключение." to "Could not resolve the server address. Check your network and try again.",
            "Нет доступной сети. Проверьте Wi-Fi или мобильный интернет." to "No network available. Check Wi-Fi or mobile data.",
            "ошибка соединения · повторить" to "connection error · retry",
            "Отключаем…" to "Disconnecting…",
            "отключаем…" to "disconnecting…",
            "Выход Италии" to "Milan, Italy",
            "выход Италии" to "Milan, Italy",
            "Выход Италия" to "Milan, Italy",
            "выход Италия" to "Milan, Italy",
            "Сброс ключей отключит выбранные подключения. Завершение сессии приложения отключает только доступ к аккаунту." to "Key reset disconnects the selected connections. Ending an app session only revokes account access."
        )
    }

    internal fun english(value: String): String {
        Regex("""^amneziawg (1\.5|3\.1)(?: не удалось обновить|: дополнительные профили временно недоступны) \(тайм-аут\)\..*$""")
            .matchEntire(value)?.let { return "amneziawg ${it.groupValues[1]} refresh timed out. Retry in Routes." }
        (additions[value] ?: additions.entries.firstOrNull { it.key.equals(value, ignoreCase = true) }?.value)?.let {
            return if (value == value.uppercase(Locale.ROOT)) it.uppercase(Locale.ROOT) else it
        }

        val upperCase = value == value.uppercase(Locale.ROOT)
        (translations[value] ?: normalizedTranslations[value.lowercase(Locale.ROOT)])?.let {
            return if (upperCase) it.uppercase(Locale.ROOT) else it
        }
        Regex("^Выбранный маршрут не прошёл HTTPS-проверку: (.+)\\. Смените обход или повторите попытку\\.$")
            .matchEntire(value)?.let {
                return "Selected route failed the HTTPS check: ${english(it.groupValues[1])}. Change the bypass setting or try again."
            }
        Regex("^проверочный сайт ответил HTTP ([0-9]+)$").matchEntire(value)?.let {
            return "the check endpoint returned HTTP ${it.groupValues[1]}"
        }
        Regex("^версия (.+)$").matchEntire(value)?.let { return "VERSION ${it.groupValues[1]}" }
        Regex("^Проверяем маршрут и интернет · (.+)$").matchEntire(value)?.let {
            return "Checking route and internet · ${it.groupValues[1]}"
        }
        Regex("^Не удалось начать вход\\. Проверь соединение и попробуй снова\\. Код: (.+)$").matchEntire(value)?.let {
            return "Could not start sign-in. Check your connection and try again. Reference: ${it.groupValues[1]}"
        }
        Regex("^Настраиваем защищённый туннель · (.+)$").matchEntire(value)?.let {
            return "Setting up the secure tunnel · ${it.groupValues[1]}"
        }
        Regex("^amneziawg (1\\.5|3\\.1): часть серверов временно не ответила\\. Доступные точки уже добавлены\\. Обновите подписку, если нужной точки нет\\.$")
            .matchEntire(value)?.let {
                return "amneziawg ${it.groupValues[1]}: some servers did not respond. Available routes are ready. Refresh if a route is missing."
            }
        Regex("^из (.+) использовано$").matchEntire(value)?.let { return "${it.groupValues[1]} used" }
        Regex("^из (.+)$").matchEntire(value)?.let { return "of ${it.groupValues[1]}" }
        Regex("^Использовано (.+) из (.+)\\. Скачано (.+), отправлено (.+)\\.$").matchEntire(value)?.let {
            return "${it.groupValues[1]} used of ${it.groupValues[2]}. ${it.groupValues[3]} downloaded, ${it.groupValues[4]} uploaded."
        }
        Regex("^Передано (.+) без заданного лимита\\. Скачано (.+), отправлено (.+)\\.$").matchEntire(value)?.let {
            return "${it.groupValues[1]} transferred with no set limit. ${it.groupValues[2]} downloaded, ${it.groupValues[3]} uploaded."
        }
        Regex("^([0-9]+) сервер · выбрать точку$").matchEntire(value)?.let { return "${it.groupValues[1]} server · choose a node" }
        Regex("^([0-9]+) сервера · выбрать точку$").matchEntire(value)?.let { return "${it.groupValues[1]} servers · choose a node" }
        Regex("^([0-9]+) серверов · выбрать точку$").matchEntire(value)?.let { return "${it.groupValues[1]} servers · choose a node" }
        Regex("^Нет профилей · обновите подписку$").matchEntire(value)?.let { return "No profiles · refresh your subscription" }
        Regex("^1 профиль загружен$").matchEntire(value)?.let { return "1 profile loaded" }
        Regex("^([0-9]+) профиля загружено$").matchEntire(value)?.let { return "${it.groupValues[1]} profiles loaded" }
        Regex("^([0-9]+) профилей загружено$").matchEntire(value)?.let { return "${it.groupValues[1]} profiles loaded" }
        Regex("^Отклик (.+)\\. Короткое нажатие проверяет один сервер, удержание — все$")
            .matchEntire(value)?.let { return "Response ${it.groupValues[1]}. Tap to check one server; press and hold to check all." }
        Regex("^Проверка маршрута: Via Proxy, Double, тайм-аут 10 секунд, метод (.+)$")
            .matchEntire(value)?.let { return "Route check: Via Proxy, Double, 10-second timeout, ${it.groupValues[1]} method" }
        Regex("^Via Proxy · Double · 10 с · (.+)$").matchEntire(value)?.let {
            return "Via Proxy · Double · 10 s · ${it.groupValues[1]}"
        }
        Regex("^Проверка маршрута: через двойной маршрут, тайм-аут 10 секунд, метод (.+)$")
            .matchEntire(value)?.let { return "Route check: double route, 10-second timeout, ${it.groupValues[1]} method" }
        Regex("^Через двойной маршрут · 10 с · (.+)$").matchEntire(value)?.let {
            return "Double route · 10 s · ${it.groupValues[1]}"
        }
        Regex("^Загружено маршрутов: ([0-9]+)\\. Текущий туннель не прерывался\\.$").matchEntire(value)?.let {
            return "Loaded routes: ${it.groupValues[1]}. Your current tunnel was not interrupted."
        }
        Regex("^[✓ ]*Маршруты обновлены \\(([0-9]+)\\)$", RegexOption.IGNORE_CASE).matchEntire(value.trim())?.let {
            return "Routes updated (${it.groupValues[1]})"
        }
        Regex("^[✓ ]*Подписка обновлена · ([0-9]+) маршрут[а-я]*$", RegexOption.IGNORE_CASE).matchEntire(value.trim())?.let {
            val count = it.groupValues[1]
            return "Subscription updated · $count " + (if (count == "1") "route" else "routes")
        }
        Regex("^Проверяем задержку (.+)$").matchEntire(value)?.let {
            return "Checking latency for ${it.groupValues[1]}"
        }
        Regex("^AmneziaWG: ([0-9]+) · Happ: ([0-9]+)$").matchEntire(value)?.let {
            return "AmneziaWG: ${it.groupValues[1]} · Happ: ${it.groupValues[2]}"
        }
        Regex("^Раскрыть выходы (.+); откроется проверка HTTP маршрутов$").matchEntire(value)?.let {
            return "Expand ${english(it.groupValues[1])} exits to start the HTTP route check"
        }
        Regex("^Качество маршрута: (.+)$").matchEntire(value)?.let {
            return "Route quality: ${it.groupValues[1].replaceFirstChar(Char::uppercase)}"
        }
        Regex("^Использовано (.+) из (.+)$").matchEntire(value)?.let {
            return "${it.groupValues[1]} used of ${it.groupValues[2]}"
        }
        Regex("^Передано (.+) · без установленного лимита$").matchEntire(value)?.let {
            return "${it.groupValues[1]} transferred · no limit set"
        }
        Regex("^(.+) · ([0-9]+) устройств · ([0-9]+) мес\\. · ([0-9]+) ₽$").matchEntire(value)?.let {
            return "${it.groupValues[1]} · ${it.groupValues[2]} devices · ${it.groupValues[3]} months · ₽${it.groupValues[4]}"
        }
        Regex("^Обращение №([0-9]+) · открыто$").matchEntire(value)?.let {
            return "Ticket #${it.groupValues[1]} · open"
        }
        Regex("^Действие отзовёт текущие ключи (.+) и может временно отключить устройства\\. Продолжить\\?$")
            .matchEntire(value)?.let {
                return "This revokes the current ${it.groupValues[1]} keys and may temporarily disconnect devices. Continue?"
            }
        Regex("^Сбросить (.+)\\?$").matchEntire(value)?.let { return "Reset ${english(it.groupValues[1])}?" }
        Regex("^([0-9]+) мес\\.$").matchEntire(value)?.let { return "${it.groupValues[1]} months" }
        Regex("^Скачиваем обновление · ([0-9]+)%$").matchEntire(value)?.let {
            return "Downloading update · ${it.groupValues[1]}%"
        }
        Regex("^Файл с GitHub будет проверен по имени пакета и подписи приложения(?: · ([0-9.]+ MB))?\\.$")
            .matchEntire(value)?.let {
                val size = it.groupValues[1].takeIf(String::isNotBlank)?.let { suffix -> " · $suffix" }.orEmpty()
                return "The GitHub file will be checked against the app package and signing certificate$size."
            }
        Regex("^Доступно обновление (.+)$").matchEntire(value)?.let { return "Update ${it.groupValues[1]} is available" }
        Regex("^Доступна версия (.+) · ([0-9.]+ MB)$").matchEntire(value)?.let {
            return "Version ${it.groupValues[1]} is available · ${it.groupValues[2]}"
        }
        Regex("^Скачать версию (.+)\\?$").matchEntire(value)?.let { return "Download version ${it.groupValues[1]}?" }
        Regex("^Проверка через (.+) завершена$").matchEntire(value)?.let {
            return "Check through ${it.groupValues[1]} complete"
        }
        Regex("^Доступна (.+)\\. Откройте официальный релиз и проверьте APK перед установкой\\.$")
            .matchEntire(value)?.let {
                return "Version ${it.groupValues[1]} is available. Open the official release and verify the APK before installing."
            }
        Regex("^Проверить задержку через выход (.+): два HTTPS-запроса HEAD или GET, тайм-аут 10 секунд$")
            .matchEntire(value)?.let {
                return "Check latency through ${it.groupValues[1]}: two HEAD or GET HTTPS requests, 10-second timeout"
            }
        Regex("^Проверка выхода через прокси: (.+)$").matchEntire(value)?.let {
            return "Proxy exit check: ${english(it.groupValues[1])}"
        }
        Regex("^Выбранный выход: (.+)$").matchEntire(value)?.let {
            return "Selected exit: ${english(it.groupValues[1])}"
        }
        Regex("^Время HTTPS-ответа через выбранный маршрут: ([0-9]+) миллисекунд$").matchEntire(value)?.let {
            return "HTTPS response time through the selected route: ${it.groupValues[1]} milliseconds"
        }
        Regex("^Проверить время HTTPS-ответа через выбранный маршрут$").matchEntire(value)?.let {
            return "Check HTTPS response time through the selected route"
        }
        Regex("^Скорость загрузки, проба ([0-9]+) с\\. Нажмите для проверки маршрутов\\.$").matchEntire(value)?.let {
            return "Download speed, ${it.groupValues[1]}-second sample. Tap to check routes."
        }
        Regex("^Медиана HTTPS-ответов через активное соединение: ([0-9]+) миллисекунд$").matchEntire(value)?.let {
            return "Median HTTPS response time through the active connection: ${it.groupValues[1]} milliseconds"
        }
        Regex("^Проверяю выход тремя HTTPS-запросами методом (.+), общий тайм-аут 8 секунд$").matchEntire(value)?.let {
            return "Checking the exit with three ${it.groupValues[1]} HTTPS requests, 8-second total timeout"
        }
        Regex("^Медиана трёх HTTPS-ответов через выбранный выход после установки TLS: ([0-9]+) миллисекунд$")
            .matchEntire(value)?.let {
                return "Median of three HTTPS response times through the selected exit after TLS setup: ${it.groupValues[1]} milliseconds"
            }
        Regex("^Среднее время HTTPS-ответа через выбранный выход после установки TLS: ([0-9]+) миллисекунд$")
            .matchEntire(value)?.let {
                return "Average HTTPS response time through the selected exit after TLS setup: ${it.groupValues[1]} milliseconds"
            }
        Regex("^Среднее время HTTPS-ответа через активное соединение после TLS: ([0-9]+) миллисекунд$")
            .matchEntire(value)?.let {
                return "Average HTTPS response time through the active connection after TLS setup: ${it.groupValues[1]} milliseconds"
            }
        Regex("^Проверяю выход через локальный прокси методом (.+), два запроса, тайм-аут 10 секунд$")
            .matchEntire(value)?.let {
                return "Checking the exit with ${it.groupValues[1]}, two requests, 10-second timeout"
            }
        Regex("^(.+)-проверка маршрута (.+): ([0-9]+) миллисекунд$").matchEntire(value)?.let {
            return "${it.groupValues[1]} route check for ${it.groupValues[2]}: ${it.groupValues[3]} milliseconds"
        }
        Regex("^Сервер маршрута (.+) не ответил$").matchEntire(value)?.let {
            return "Route server ${it.groupValues[1]} did not respond"
        }
        Regex("^Для маршрута (.+) нет проверяемых серверов$").matchEntire(value)?.let {
            return "No checkable servers for route ${it.groupValues[1]}"
        }
        Regex("^Проверка всех серверов (.+): (.+)$").matchEntire(value)?.let {
            return "All-node check for ${it.groupValues[1]}: ${it.groupValues[2]}"
        }
        return value
            .replace("Санкт-Петербург", "Saint Petersburg")
            .replace("Франкфурт", "Frankfurt")
            .replace("Хельсинки", "Helsinki")
            .replace("Амстердам", "Amsterdam")
            .replace("Петербург", "Saint Petersburg")
            .replace("Нидерланды", "Netherlands")
            .replace("Германия", "Germany")
            .replace("Финляндия", "Finland")
            .replace("Россия", "Russia")
            .replace("мс", "ms")
    }

    private val translations = appLanguageTranslations

    private val normalizedTranslations by lazy {
        translations.entries.associate { it.key.lowercase(Locale.ROOT) to it.value }
    }
}
