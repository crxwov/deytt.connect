<p align="center">
  <img src="assets/deytt-connect-banner-2026.png" alt="deytt./connect — vpn-клиент для android и windows с дейтти" width="100%">
</p>

<p align="center">
  <a href="#скачать"><img src="assets/readme-nav-download-compact.svg" alt="скачать" width="116" height="45"></a>
  <a href="#начать"><img src="assets/readme-nav-start-compact.svg" alt="как начать" width="131" height="45"></a>
  <a href="#что-внутри"><img src="assets/readme-nav-features-compact.svg" alt="возможности" width="146" height="45"></a>
  <a href="#поддержка"><img src="assets/readme-nav-support-compact.svg" alt="поддержка" width="135" height="45"></a>
</p>

## скачать

<p align="center">
  <a href="https://deytt.space/connect/releases/deytt-connect-0.11.182.apk"><img src="assets/download-android-compact.svg" alt="скачать apk для android 7.0 и новее" width="270" height="72"></a>
  <a href="https://deytt.space/connect/releases/DEYTTConnect-Windows-0.11.182.msi"><img src="assets/download-windows-compact.svg" alt="скачать msi для windows 10 1809 и новее, x64" width="270" height="72"></a>
</p>

<p align="center">
  <sub>релиз <a href="https://github.com/crxwov/deytt.connect/releases/tag/connect./0.11.182">0.11.182</a> · <a href="https://deytt.space/download/">новые версии</a> · <a href="https://github.com/crxwov/deytt.connect/releases/latest">github и sha-256</a><br>
  android: универсальный apk, приложения нет в google play · windows: msi без цифровой подписи</sub>
</p>

<details>
<summary>установка и требования</summary>

- **android 7.0 и новее:** arm64, armv7 и x86_64 в одном apk. установи файл; если система попросит, разреши установку из выбранного источника.
- **windows 10 1809 и новее, x64:** запусти msi и подтверди запрос прав администратора для установки vpn-службы. при необходимости установщик загрузит [webview2](https://developer.microsoft.com/microsoft-edge/webview2/).
- контрольные суммы sha-256 приложены к [релизу](https://github.com/crxwov/deytt.connect/releases/latest).

</details>

## начать

<ol>
  <li><p><strong>получи доступ</strong><br>открой <a href="https://t.me/deyttbot">@deyttbot</a> или используй существующий аккаунт.</p></li>
  <li><p><strong>войди в приложение</strong><br>установи клиент и авторизуйся через telegram.</p></li>
  <li><p><strong>выбери маршрут</strong><br>начни с автоподбора или выбери доступную страну и протокол.</p></li>
  <li><p><strong>подключись</strong><br>нажми кнопку подключения. на android подтверди системный запрос на vpn.</p></li>
</ol>

<sub>телефон и компьютер занимают разные слоты аккаунта. маршруты зависят от подписки.</sub>

## что внутри

<table>
  <tr>
    <td width="50%" valign="top"><strong>маршрут перед глазами</strong><p>глобус показывает страны, точки выхода и направление соединения.</p></td>
    <td width="50%" valign="top"><strong>меньше ручного выбора</strong><p>автоподбор находит доступный маршрут без перебора протоколов.</p></td>
  </tr>
  <tr>
    <td valign="top"><strong>отклик и скорость</strong><p>проверяй соединение прямо в приложении.</p></td>
    <td valign="top"><strong>свои правила трафика</strong><p><a href="docs/split-tunneling.md">раздельная маршрутизация</a> управляет обходом vpn.</p></td>
  </tr>
  <tr>
    <td valign="top"><strong>интерфейс под тебя</strong><p>светлая и тёмная темы, русский и английский языки.</p></td>
    <td valign="top"><strong>дейтти рядом</strong><p>пиксельный динозавр гуляет по интерфейсу, реагирует на взаимодействие и засыпает.</p></td>
  </tr>
</table>

## протоколы и маршруты

<p align="center"><code>vless</code> · <code>trojan</code> · <code>hysteria 2</code> · <code>tuic</code><br><code>amneziawg</code> · <code>lte</code> · <code>openflux</code></p>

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

протоколы, страны и режимы доступны по составу подписки и возможностям платформы. название протокола само по себе не гарантирует работу в любой сети; при проблемах попробуй автоподбор или другой доступный маршрут.

</details>

## открытый исходный код

**изучай, собирай, участвуй.** код клиента открыт под [gnu gpl-3.0-or-later](LICENSE).

можно собрать свою версию и предложить изменения на условиях лицензии. доступ к сервису deytt. оформляется отдельно.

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

## поддержка

<p align="center">
  <a href="https://t.me/deyttbot"><img src="assets/readme-telegram.svg" alt="telegram-бот — помощь с аккаунтом и подключением" width="220" height="52"></a>
  <a href="https://github.com/crxwov/deytt.connect/issues"><img src="assets/readme-issues.svg" alt="сообщить об ошибке или предложить идею" width="220" height="52"></a>
</p>

**аккаунт и подключение** — в telegram-боте. **ошибки и предложения** — в issues.

для ошибки укажи платформу, версию приложения и шаги воспроизведения.

**issues видны всем.** не добавляй коды входа, ссылки подписки, vpn-ключи, конфигурации, ip-адреса и данные аккаунта.

об уязвимости сообщай приватно через [security advisory](https://github.com/crxwov/deytt.connect/security/advisories/new). порядок обращения — в [политике безопасности](SECURITY.md).

<p align="center"><sub><a href="https://deytt.space/info/">условия и конфиденциальность</a> · <a href="https://deytt.space/">deytt.space</a> · <a href="LICENSE">gnu gpl-3.0-or-later</a></sub></p>
