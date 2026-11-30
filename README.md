<p align="center">
  <img src="assets/deytt-connect-banner-2026.png" alt="deytt./connect — vpn-клиент для android и windows с дейтти" width="100%">
</p>

<p align="center">
  <a href="#скачать"><img src="assets/readme-nav-download-compact.svg" alt="скачать" width="116" height="45"></a>
  <a href="#начать"><img src="assets/readme-nav-start-compact.svg" alt="как начать" width="131" height="45"></a>
  <a href="#что-внутри"><img src="assets/readme-nav-features-compact.svg" alt="возможности" width="146" height="45"></a>
  <a href="#поддержка"><img src="assets/readme-nav-support-compact.svg" alt="поддержка" width="135" height="45"></a>
</p>

<h2 align="center">скачать</h2>

<p align="center">
  <a href="https://deytt.space/connect/releases/deytt-connect-0.11.182.apk"><img src="assets/download-android-action.svg" alt="скачать apk для android 7.0 и новее" width="270" height="72"></a>
  <a href="https://deytt.space/connect/releases/DEYTTConnect-Windows-0.11.182.msi"><img src="assets/download-windows-action.svg" alt="скачать msi для windows 10 1809 и новее, x64" width="270" height="72"></a>
</p>

<p align="center">
  <img src="assets/readme-panel-release-1-styled.svg" alt="android универсальный apk. приложения нет в google play." width="380" height="100">
  <img src="assets/readme-panel-release-2-styled.svg" alt="windows установщик msi без цифровой подписи." width="380" height="100">
</p>

<details>
<summary>установка, релизы и контрольные суммы</summary>

[релиз 0.11.182](https://github.com/crxwov/deytt.connect/releases/tag/connect./0.11.182) · [новые версии](https://deytt.space/download/)

- **android 7.0 и новее:** arm64, armv7 и x86_64 в одном apk. установи файл; если система попросит, разреши установку из выбранного источника.
- **windows 10 1809 и новее, x64:** запусти msi и подтверди запрос прав администратора для установки vpn-службы. при необходимости установщик загрузит [webview2](https://developer.microsoft.com/microsoft-edge/webview2/).
- контрольные суммы sha-256 приложены к [релизу](https://github.com/crxwov/deytt.connect/releases/latest).

</details>

<h2 align="center">начать</h2>

<p align="center">
  <a href="https://t.me/deyttbot"><img src="assets/readme-panel-start-1-styled.svg" alt="1. оформи доступ открой @deyttbot или используй существующий аккаунт." width="380" height="120"></a>
  <img src="assets/readme-panel-start-2-styled.svg" alt="2. войди установи клиент и войди через telegram." width="380" height="120">
</p>

<p align="center">
  <img src="assets/readme-panel-start-3-styled.svg" alt="3. выбери маршрут выбери страну и протокол или оставь автоподбор." width="380" height="120">
  <img src="assets/readme-panel-start-4-styled.svg" alt="4. подключись на android подтверди системный запрос. телефон и компьютер используют отдельные слоты." width="380" height="120">
</p>

<h2 align="center">что внутри</h2>

<p align="center">
  <img src="assets/readme-panel-features-1-styled.svg" alt="глобус и автоподбор смотри маршрут на карте или доверь выбор клиенту." width="380" height="100">
  <img src="assets/readme-panel-features-2-styled.svg" alt="пинг и скорость проверяй соединение на главном экране." width="380" height="100">
</p>

<p align="center">
  <a href="docs/split-tunneling.md"><img src="assets/readme-panel-features-3-styled.svg" alt="раздельная маршрутизация направляй часть трафика мимо vpn." width="380" height="100"></a>
  <img src="assets/readme-panel-features-4-styled.svg" alt="темы, языки и дейтти светлая и тёмная темы, русский и английский интерфейс, пиксельный динозавр." width="380" height="100">
</p>

<h2 align="center">протоколы и маршруты</h2>

<p align="center"><img src="assets/readme-panel-protocols.svg" alt="протоколы. vless, trojan, hysteria 2, tuic, amneziawg, lte и openflux. доступность зависит от подписки и платформы." width="380" height="121"></p>

<details>
<summary>поддерживаемые протоколы и режимы</summary>

| протокол или режим | что поддерживается |
| --- | --- |
| vless | reality, xhttp, websocket и httpupgrade — в зависимости от выданного профиля |
| trojan | маршруты из подписки |
| hysteria 2 | прямые маршруты через quic |
| tuic | дополнительные quic-маршруты |
| amneziawg | профили 3.1 и 1.5 |
| lte | отдельные маршруты для ограниченных мобильных сетей, если доступны в аккаунте |
| openflux | дополнительный режим обхода на android, если выдан подпиской |

доступные маршруты зависят от подписки и платформы. если соединение не работает, попробуй автоподбор или другой маршрут.

</details>

<h2 align="center">открытый исходный код</h2>

<p align="center"><img src="assets/readme-panel-source.svg" alt="открытый клиент. исходный код под лицензией gnu gpl-3.0-or-later. доступ к сервису оформляется отдельно." width="380" height="121"></p>

<p align="center">
  <a href="CONTRIBUTING.md"><img src="assets/readme-source.svg" alt="участвовать в разработке" width="220" height="52"></a>
  <a href="docs/README.md"><img src="assets/readme-docs.svg" alt="документация проекта" width="220" height="52"></a>
</p>

<details>
<summary>структура проекта и сборка</summary>

| каталог | содержимое |
| --- | --- |
| [app](app/) | приложение для android |
| [windows](windows/) | клиент, vpn-служба и установщик для windows |
| [awg-tunnel](awg-tunnel/) | интеграция amneziawg |
| [openflux-tunnel](openflux-tunnel/) | интеграция openflux для android |
| [docs](docs/) | устройство приложения, сборка, проверки и выпуск |

[сборка и подпись](docs/release-security.md) · [лицензии компонентов](THIRD-PARTY-NOTICES.md) · [атрибуция материалов](THIRD_PARTY_NOTICES.md)

</details>

<h2 align="center">поддержка</h2>

<p align="center">
  <a href="https://t.me/deyttbot"><img src="assets/readme-telegram.svg" alt="telegram-бот — помощь с аккаунтом и подключением" width="220" height="52"></a>
  <a href="https://github.com/crxwov/deytt.connect/issues"><img src="assets/readme-issues.svg" alt="сообщить об ошибке или предложить идею" width="220" height="52"></a>
</p>

<p align="center">
  <a href="https://github.com/crxwov/deytt.connect/issues"><img src="assets/readme-panel-support-1-styled.svg" alt="сообщить об ошибке укажи платформу, версию клиента и шаги, на которых возникает ошибка." width="380" height="120"></a>
  <img src="assets/readme-panel-support-2-styled.svg" alt="публичные issues не публикуй данные аккаунта, коды входа, ссылки подписки, ключи, конфигурации и ip- адреса." width="380" height="120">
</p>

<details>
<summary>безопасность и условия</summary>

об уязвимости сообщай приватно через [security advisory](https://github.com/crxwov/deytt.connect/security/advisories/new). порядок обращения — в [политике безопасности](SECURITY.md).

<p><a href="https://deytt.space/info/">условия и конфиденциальность</a> · <a href="https://deytt.space/">deytt.space</a> · <a href="LICENSE">gnu gpl-3.0-or-later</a></p>

</details>
