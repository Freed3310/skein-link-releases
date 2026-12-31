<h1 align="center">Skein Link</h1>

<p align="center">
  <strong>Android ↔ macOS / Windows</strong><br>
  <a href="#русский">Русский</a> · <a href="#english">English</a>
</p>

<p align="center">
  <img alt="Kotlin" src="https://img.shields.io/badge/Kotlin-6B3FC7?style=for-the-badge&amp;logo=kotlin&amp;logoColor=white">
  <img alt="C#" src="https://img.shields.io/badge/C%23-512BD4?style=for-the-badge&amp;logo=dotnet&amp;logoColor=white">
  <img alt="Swift" src="https://img.shields.io/badge/Swift-AD411F?style=for-the-badge&amp;logo=swift&amp;logoColor=white">
  <a href="https://boosty.to/skein_link/donate"><img alt="Поддержать проект" src="https://img.shields.io/badge/%D0%9F%D0%BE%D0%B4%D0%B4%D0%B5%D1%80%D0%B6%D0%B0%D1%82%D1%8C%20%D0%BF%D1%80%D0%BE%D0%B5%D0%BA%D1%82-C4263E?style=for-the-badge"></a>
</p>

---

## Русский

Skein Link связывает телефон на Android с Mac или ПК на Windows. Скопируйте ссылку на телефоне и вставьте её на компьютере. Или откройте фотографии с телефона на большом экране и сохраните нужные.

[📦 Установка](#как-начать) · [🌐 Свой сервер](#как-связать-устройства-через-интернет)

### Что можно делать

**На macOS и Windows**

- Копируйте текст и изображения между телефоном и компьютером.
- Отправляйте файлы в обе стороны и просматривайте фотографии с телефона.
- Читайте уведомления, открывайте контакты и переписку, получайте одноразовые коды из SMS.
- Выведите экран телефона на компьютер и управляйте Android мышью и клавиатурой.
- Если телефон потерялся рядом, включите на нём звуковой сигнал или фонарик.

### Как начать

На [странице релизов](https://github.com/Freed3310/skein-link-releases/releases) выберите одну версию и скачайте два файла. Для телефона нужен APK, для компьютера выберите установщик под свою систему.

| Устройство | Файл | Как установить |
| --- | --- | --- |
| Android 12L и новее | `Skein-Link-Android.apk` | Откройте APK на телефоне. Если Android запросит разрешение на установку, выдайте его приложению, из которого открыли файл. |
| Windows 10 (сборка 18362 и новее) или Windows 11, x64 | `Skein-Link-Windows-x64.exe` | Запустите установщик и следуйте подсказкам. |
| macOS 13 и новее, Intel или Apple Silicon | `Skein-Link-macOS.dmg` | Откройте DMG, перетащите Skein Link в «Программы» и запустите оттуда. |

> Установщик Windows без цифровой подписи. Версия для Mac подписана сертификатом Apple Development. macOS может заблокировать первый запуск [Справка Apple](https://support.apple.com/ru-ru/102445).

Если на компьютере нет подходящего Visual C++ x64, отметьте его загрузку в мастере установки Windows. Откроется установщик Microsoft. Можно заранее [скачать пакет вручную](https://aka.ms/vc14/vc_redist.x64.exe).

Для настройки через ADB скачайте [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools). Распакуйте папку `platform-tools` в домашний каталог или задайте полный путь к `adb` или `adb.exe` в переменной окружения `SKEINLINK_ADB` и перезапустите приложение.

### Как подключить телефон

1. Подключите телефон и компьютер к одной сети Wi-Fi. Откройте Skein Link на обоих устройствах.
2. Покажите QR-код на компьютере и отсканируйте его в Skein Link на телефоне.
3. Сравните коды на двух экранах. Если они совпадают, подтвердите подключение на обоих устройствах.
4. Скопируйте текст на телефоне и вставьте его на компьютере, чтобы проверить связь.

### Приватность и связь

По общей сети Wi-Fi или USB устройства обмениваются данными напрямую. Когда устройства рядом, Bluetooth позволяет передавать текст и уведомления. Для файлов и трансляции экрана одного Bluetooth недостаточно.

Данные шифруются между устройствами. Google ML Kit передаёт Google показатели работы и использования. [Подробнее](PRIVACY.md). Для связи через интернет можно настроить свой relay. При работе через мобильную сеть оператор может взимать плату за трафик.

### Как связать устройства через интернет

Если компьютер остался дома, а телефон подключён к мобильной сети, устройства могут связаться через ваш сервер. Для этого на сервер нужно установить relay. Он пересылает зашифрованные данные, пока оба устройства онлайн.

<a name="relay-setup-ru"></a>

#### Подготовьте сервер

1. Возьмите VDS – виртуальный сервер в интернете. Для команд ниже подойдёт Ubuntu 24.04 с публичным IPv4. Вам нужен вход по SSH и возможность запускать команды через `sudo`.
2. Придумайте имя для сервера, например `relay.example.com`. В настройках вашего домена создайте только запись типа `A` (без `AAAA`), которая связывает это имя с IPv4-адресом сервера.
3. Откройте входящие порты **58000/TCP** для relay и **80/TCP** для сертификата. Проверьте настройки и у провайдера, и на самом сервере. Оставьте порт 80 свободным, чтобы Certbot мог получить и продлевать сертификат. [Как Certbot использует порт 80](https://eff-certbot.readthedocs.io/en/stable/using.html#standalone)
4. Скачайте `Skein-Link-Relay.zip` из того же релиза и скопируйте его через SFTP в домашнюю папку на сервере. Дальше выполните [команды для Ubuntu](#ubuntu).

#### Добавьте сервер в Skein Link

1. Пока телефон и компьютер на связи, откройте **Настройки → Устройства и подключение** на Windows или macOS или **Настройки → Подключение** на Android.
2. Убедитесь, что включён переключатель **При отсутствии общего Wi-Fi синхронизироваться через мобильный интернет** – под ним появится поле **Свой relay**.
3. Впишите имя сервера и порт, например `relay.example.com:58000`. Нажмите **Проверить**, потом **Сохранить**. Skein Link сам отправит адрес на второе устройство.
4. Убедитесь, что адрес появился на обоих устройствах. Отключите USB-кабель между компьютером и телефоном, подключите их к разным сетям и попробуйте отправить небольшой файл.

Если **Проверить** выдаёт ошибку, посмотрите, указывает ли имя на нужный IP, открыт ли порт 58000 и действует ли сертификат. Имя сервера в сертификате и в приложении должно совпадать.

Чтобы временно отключить relay, выключите синхронизацию через мобильный интернет. Чтобы удалить адрес, сотрите его в поле **Свой relay** и нажмите **Сохранить**, пока устройства ещё на связи.

### Лицензия

Код Skein Link для Android, macOS и Windows, а также код relay распространяются по [GNU Affero General Public License версии 3](LICENSE) (`AGPL-3.0-only`). Для сторонних компонентов действуют их собственные лицензии.

Для отдельных компонентов Google и Microsoft действует [дополнительное разрешение по §7](EXCEPTION.txt). [Уведомления](NOTICE) и [лицензии зависимостей](licenses/) также доступны в разделе «О приложении».

[SBOM в формате CycloneDX 1.6](SBOM.cdx.json) перечисляет зависимости каждой платформы, включая транзитивные. Внешние компоненты помечены в описании. Для проверки скачанных сборок используйте `SHA256SUMS` из того же релиза.

[Как предложить изменение](CONTRIBUTING.md)

### Сборка из исходников

Сохраните структуру репозитория. Все сборки используют тексты лицензий из корня.

- Android и relay. Использованы Android SDK 37, Gradle 9.7.1, JDK 25 для Gradle и JDK 17 для relay. В `android` выполните `./gradlew :app:assembleRelease :cloud-relay:distZip`. Для подписи APK задайте путь к своему файлу свойств (`storeFile`, `storePassword`, `keyAlias`, `keyPassword`) в `SKEINLINK_KEYSTORE_PROPERTIES`.
- macOS (Xcode 27.0, XcodeGen 2.46.0). В `macos` выполните `xcodegen generate`, откройте проект в Xcode и выберите свою команду для подписи.
- Windows x64. Установите .NET SDK 8.0.428, средства сборки Visual C++, Windows SDK и Inno Setup 6.7.3. В PowerShell из `windows` выполните `./installer/Build-Installer.ps1 -Version 0.2.0 -OutputName Skein-Link-Windows-x64`.

[Безопасность](SECURITY.md) · [Название и логотип](TRADEMARK.md)

### Поддержка

Если возникли вопросы или нашли ошибку, пишите на [skein-link@yandex.ru](mailto:skein-link@yandex.ru).

---

## English

Skein Link connects your Android phone to a Mac or Windows PC. Copy a link on your phone and paste it on your computer. Or browse your phone’s photos on a bigger screen and save the ones you want.

[📦 Installation](#get-started) · [🌐 Your own server](#connect-over-the-internet)

<a href="https://boosty.to/skein_link/donate"><img alt="Support the project" src="https://img.shields.io/badge/Support%20the%20project-C4263E?style=for-the-badge"></a>

### What you can do

**On both macOS and Windows**

- Copy text and images between your phone and computer.
- Send files in either direction and browse photos on your phone.
- Read notifications, view contacts and conversations, and receive one-time SMS codes.
- Mirror your phone’s screen on your computer and control Android with your mouse and keyboard.
- Find a nearby phone by making it ring or turning on its flashlight.

### Get started

Choose a version on the [releases page](https://github.com/Freed3310/skein-link-releases/releases) and download two files from that release. Get the APK for your phone and the installer for your computer.

| Device | File | Installation |
| --- | --- | --- |
| Android 12L or later | `Skein-Link-Android.apk` | Open the APK on your phone. If prompted, allow the app you opened it from to install apps. |
| Windows 10 (build 18362 or later) or Windows 11, x64 | `Skein-Link-Windows-x64.exe` | Run the installer and follow the prompts. |
| macOS 13 or later, Intel or Apple Silicon | `Skein-Link-macOS.dmg` | Open the DMG, drag Skein Link to Applications, and launch it from there. |

> The Windows installer is unsigned. The Mac app is signed with an Apple Development certificate and is not notarized. macOS may block the first launch. [Apple Support](https://support.apple.com/en-us/102445)

If a suitable Visual C++ x64 runtime is missing, select its download in Windows setup. Microsoft’s installer will open. You can also [download it manually](https://aka.ms/vc14/vc_redist.x64.exe) in advance.

For ADB setup, download [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools). Extract the `platform-tools` folder into your home directory or set `SKEINLINK_ADB` to the absolute path of `adb` or `adb.exe` and restart the app.

### Pair your phone

1. Connect your phone and computer to the same Wi-Fi network. Open Skein Link on both devices.
2. Display the QR code on your computer and scan it in Skein Link on your phone.
3. Compare the codes on both screens. If they match, confirm on both devices.
4. To check the connection, copy some text on your phone and paste it on your computer.

### Privacy and connections

Your devices communicate directly over a shared Wi-Fi network or USB. When the devices are nearby, Bluetooth can carry text and notifications. Files and screen sharing require more than Bluetooth alone.

Data is encrypted between devices. Google ML Kit sends performance and usage metrics to Google. [Privacy details](PRIVACY.md). You can set up your own relay to connect over the internet. Mobile data charges may apply.

### Connect over the internet

If your computer is at home and your phone is on mobile data, you can connect them through your own server. Install the relay on the server to forward encrypted data while both devices are online.

<a name="relay-setup-en"></a>

#### Set up the server

1. Get a VPS, a virtual server on the internet. The steps below use Ubuntu 24.04 with a public IPv4 address. You’ll need to connect over SSH and run commands with `sudo`.
2. Pick a name for your server, such as `relay.example.com`. In your domain’s DNS settings, add only an `A` record (no `AAAA` record) pointing that name to the server’s IPv4 address.
3. Open **58000/TCP** for the relay and **80/TCP** for the certificate. Check the firewall at your hosting provider and on the server itself. Keep port 80 free so Certbot can get and renew the certificate. [How Certbot uses port 80](https://eff-certbot.readthedocs.io/en/stable/using.html#standalone)
4. Download `Skein-Link-Relay.zip` from the same release and copy it to your home folder on the server over SFTP. Then follow the [Ubuntu commands](#ubuntu).

#### Add the server in Skein Link

1. While your computer and phone are connected, open **Settings → Devices and connection** on Windows or macOS or **Settings → Connection** on Android.
2. Make sure **Sync over mobile internet when no shared Wi-Fi is available** is turned on. **Own relay** will appear below the switch.
3. Enter your server’s name and port, such as `relay.example.com:58000`. Click **Check**, then **Save**. Skein Link sends the address to the other device for you.
4. Check that the address appears on both devices. Unplug any USB cable between your computer and phone, put them on different networks, and try sending a small file.

If **Check** shows an error, make sure the name points to the right IP, port 58000 is open, and the certificate is still valid. The server name in your certificate and in the app must match.

To pause the relay, turn off syncing over mobile internet. To remove the address, clear **Own relay** and click **Save** while the devices are still connected.

### License

The Skein Link code for Android, macOS, Windows, and the relay is licensed under the [GNU Affero General Public License, version 3](LICENSE) (`AGPL-3.0-only`). Third-party components retain their own licenses.

An [additional permission under section 7](EXCEPTION.txt) covers selected Google and Microsoft components. [Notices](NOTICE) and [dependency licenses](licenses/) are also available under About.

The [CycloneDX 1.6 SBOM](SBOM.cdx.json) lists dependencies by platform, including transitive dependencies. Descriptions identify external prerequisites. Verify downloads against `SHA256SUMS` from the same release.

[Contributing](CONTRIBUTING.md)

### Building from source

Keep the repository layout intact. All packages use the license texts at the root.

- Android and relay. Tested with Android SDK 37, Gradle 9.7.1, JDK 25 for Gradle and JDK 17 for the relay. In `android`, run `./gradlew :app:assembleRelease :cloud-relay:distZip`. To sign the APK, set `SKEINLINK_KEYSTORE_PROPERTIES` to your signing properties file (`storeFile`, `storePassword`, `keyAlias`, `keyPassword`).
- macOS (Xcode 27.0, XcodeGen 2.46.0). In `macos`, run `xcodegen generate`, open the project in Xcode and select your signing team.
- Windows x64. Install the .NET SDK 8.0.428, Visual C++ build tools, Windows SDK and Inno Setup 6.7.3. In PowerShell from `windows`, run `./installer/Build-Installer.ps1 -Version 0.2.0 -OutputName Skein-Link-Windows-x64`.

[Security](SECURITY.md) · [Name and logo](TRADEMARK.md)

### Support

For questions or bug reports, reach out at [skein-link@yandex.ru](mailto:skein-link@yandex.ru).

---

## Ubuntu

Подключитесь к серверу по SSH и выполните шаги по порядку.

Connect to your server over SSH and run the steps in order.

<details>
<summary><strong>1. Установите relay и получите сертификат · Install the relay and get a certificate</strong></summary>

Замените `relay.example.com` на имя своего сервера. В конце Certbot попросит подтвердить условия использования (и при желании ввести email).

Replace `relay.example.com` with your own server name. At the end, Certbot will ask you to accept the terms of service (and optionally enter an email).

```bash
RELAY_HOST=relay.example.com

sudo apt update
sudo apt install -y openjdk-17-jre-headless certbot openssl unzip

getent passwd skeinlink-relay >/dev/null ||
  sudo useradd --system --user-group --no-create-home \
    --shell /usr/sbin/nologin skeinlink-relay
sudo install -d -m 0755 /opt/skeinlink-relay
sudo unzip -qo "$HOME/Skein-Link-Relay.zip" -d /opt/skeinlink-relay
RELAY_DIR=$(find /opt/skeinlink-relay -mindepth 1 -maxdepth 1 -type d -name 'cloud-relay-*' | sort -V | tail -n 1)
sudo ln -sfn "$RELAY_DIR" /opt/skeinlink-relay/current
sudo chmod 0755 /opt/skeinlink-relay/current/bin/cloud-relay
sudo install -d -m 0750 -o root -g skeinlink-relay /etc/skeinlink-relay
printf '%s\n' "$RELAY_HOST" | sudo tee /etc/skeinlink-relay/hostname >/dev/null

sudo certbot certonly --standalone --cert-name "$RELAY_HOST" -d "$RELAY_HOST"
```

</details>

<details>
<summary><strong>2. Настройте автозапуск · Set up automatic startup</strong></summary>

Эта служба будет запускать relay при включении сервера.

This service starts the relay whenever the server boots.

```bash
sudo tee /etc/systemd/system/skeinlink-relay.service >/dev/null <<'UNIT'
[Unit]
Description=Skein Link relay
After=network-online.target
Wants=network-online.target

[Service]
User=skeinlink-relay
Group=skeinlink-relay
Environment="JAVA_OPTS=-Xms64m -Xmx256m"
Environment=SKEINLINK_RELAY_TLS_KEYSTORE=/etc/skeinlink-relay/relay.p12
Environment=SKEINLINK_RELAY_TLS_PASSWORD_FILE=/etc/skeinlink-relay/tls-password
ExecStart=/opt/skeinlink-relay/current/bin/cloud-relay 58000
Restart=on-failure
RestartSec=3
SuccessExitStatus=143
NoNewPrivileges=true
PrivateTmp=true
ProtectHome=true
ProtectSystem=strict
UMask=0077

[Install]
WantedBy=multi-user.target
UNIT

sudo systemctl daemon-reload
```

</details>

<details>
<summary><strong>3. Запустите relay и включите продление сертификата · Start the relay and set up certificate renewal</strong></summary>

```bash
sudo install -d /etc/letsencrypt/renewal-hooks/deploy
sudo tee /etc/letsencrypt/renewal-hooks/deploy/skeinlink-relay >/dev/null <<'HOOK'
#!/bin/sh
set -eu

config=/etc/skeinlink-relay
lineage="/etc/letsencrypt/live/$(cat "$config/hostname")"
[ "${RENEWED_LINEAGE:-}" = "$lineage" ] || exit 0

umask 027
password="$config/tls-password"
if [ ! -s "$password" ]; then
  openssl rand -base64 32 >"$password"
fi
chown root:skeinlink-relay "$password"
chmod 0640 "$password"

tmp=$(mktemp "$config/relay.p12.XXXXXX")
trap 'rm -f "$tmp"' EXIT
openssl pkcs12 -export \
  -in "$lineage/fullchain.pem" -inkey "$lineage/privkey.pem" \
  -out "$tmp" -passout "file:$password"
chown root:skeinlink-relay "$tmp"
chmod 0640 "$tmp"
mv -f "$tmp" "$config/relay.p12"
systemctl try-restart skeinlink-relay.service
HOOK

sudo chmod 0755 /etc/letsencrypt/renewal-hooks/deploy/skeinlink-relay
RELAY_HOST=$(sudo cat /etc/skeinlink-relay/hostname)
sudo env RENEWED_LINEAGE="/etc/letsencrypt/live/$RELAY_HOST" \
  /etc/letsencrypt/renewal-hooks/deploy/skeinlink-relay
sudo systemctl enable --now skeinlink-relay.service certbot.timer
sudo systemctl --no-pager status skeinlink-relay.service
sudo certbot renew --cert-name "$RELAY_HOST" --dry-run
```

Если relay не запустился, посмотрите последние записи в журнале.

If the relay won’t start, check its latest log messages.

```bash
sudo journalctl -u skeinlink-relay.service -n 30 --no-pager
```

</details>
