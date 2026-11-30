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

<table width="100%" role="presentation">
<tr><td>

<p>
  релиз <a href="https://github.com/crxwov/deytt.connect/releases/tag/connect./0.11.182">0.11.182</a> · <a href="https://deytt.space/download/">новые версии</a> · <a href="https://github.com/crxwov/deytt.connect/releases/latest">github и sha-256</a></p>

<p>
  android: универсальный apk, приложения нет в google play · windows: msi без цифровой подписи
</p>

<details>
<summary>установка и требования</summary>

- **android 7.0 и новее:** arm64, armv7 и x86_64 в одном apk. установи файл; если система попросит, разреши установку из выбранного источника.
- **windows 10 1809 и новее, x64:** запусти msi и подтверди запрос прав администратора для установки vpn-службы. при необходимости установщик загрузит [webview2](https://developer.microsoft.com/microsoft-edge/webview2/).
- контрольные суммы sha-256 приложены к [релизу](https://github.com/crxwov/deytt.connect/releases/latest).

</details>

</td></tr>
</table>

<h2 align="center">начать</h2>

<table width="100%" role="presentation">
<tr><td>

1. оформи доступ через [@deyttbot](https://t.me/deyttbot). если аккаунт уже есть, перейди к установке.
2. установи клиент и войди через telegram.
3. выбери страну и протокол или оставь автоподбор.
4. нажми «подключиться». на android подтверди запрос системы.

телефон и компьютер используют отдельные слоты. список маршрутов зависит от подписки.

</td></tr>
</table>

<h2 align="center">что внутри</h2>

<table>
  <tr>
    <td width="50%" valign="top"><strong>глобус</strong><p>показывает страну, точку выхода и направление соединения.</p></td>
    <td width="50%" valign="top"><strong>автоподбор</strong><p>клиент сам выбирает доступный маршрут.</p></td>
  </tr>
  <tr>
    <td valign="top"><strong>отклик и скорость</strong><p>пинг и скорость видны на главном экране.</p></td>
    <td valign="top"><strong>раздельная маршрутизация</strong><p><a href="docs/split-tunneling.md">раздельная маршрутизация</a> позволяет направить часть трафика мимо vpn.</p></td>
  </tr>
  <tr>
    <td valign="top"><strong>темы и языки</strong><p>светлая и тёмная темы, русский и английский языки.</p></td>
    <td valign="top"><strong>дейтти</strong><p>пиксельный динозавр гуляет по экрану и засыпает.</p></td>
  </tr>
</table>

<h2 align="center">протоколы и маршруты</h2>

<table width="100%" role="presentation">
<tr><td>

vless · trojan · hysteria 2 · tuic · amneziawg · lte · openflux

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

</td></tr>
</table>

<h2 align="center">открытый исходный код</h2>

<table width="100%" role="presentation">
<tr><td>

клиент распространяется под лицензией [gnu gpl-3.0-or-later](LICENSE). в документации описано, как собрать приложение и предложить изменения. доступ к сервису deytt. оформляется отдельно.

</td></tr>
</table>

<p align="center">
  <a href="CONTRIBUTING.md"><img src="assets/readme-source.svg" alt="участвовать в разработке" width="220" height="52"></a>
  <a href="docs/README.md"><img src="assets/readme-docs.svg" alt="документация проекта" width="220" height="52"></a>
</p>

<table width="100%" role="presentation">
<tr><td>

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

</td></tr>
</table>

<h2 align="center">поддержка</h2>

<p align="center">
  <a href="https://t.me/deyttbot"><img src="assets/readme-telegram.svg" alt="telegram-бот — помощь с аккаунтом и подключением" width="220" height="52"></a>
  <a href="https://github.com/crxwov/deytt.connect/issues"><img src="assets/readme-issues.svg" alt="сообщить об ошибке или предложить идею" width="220" height="52"></a>
</p>

<table width="100%" role="presentation">
<tr><td>

если сообщаешь об ошибке, укажи платформу, версию клиента и что нужно сделать, чтобы её повторить.

**issues видны всем.** не добавляй коды входа, ссылки подписки, vpn-ключи, конфигурации, ip-адреса и данные аккаунта.

об уязвимости сообщай приватно через [security advisory](https://github.com/crxwov/deytt.connect/security/advisories/new). порядок обращения — в [политике безопасности](SECURITY.md).

<p><a href="https://deytt.space/info/">условия и конфиденциальность</a> · <a href="https://deytt.space/">deytt.space</a> · <a href="LICENSE">gnu gpl-3.0-or-later</a></p>

</td></tr>
</table>
