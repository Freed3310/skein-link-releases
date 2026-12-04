<h1 align="center">Skein Link</h1>

<p align="center">
  <strong>Android ↔ Mac</strong><br>
  <a href="#русский">Русский</a> · <a href="#english">English</a>
</p>

<p align="center">
  <img alt="Kotlin" src="https://img.shields.io/badge/Kotlin-6B3FC7?style=for-the-badge&amp;logo=kotlin&amp;logoColor=white">
  <img alt="Swift" src="https://img.shields.io/badge/Swift-AD411F?style=for-the-badge&amp;logo=swift&amp;logoColor=white">
  <a href="https://boosty.to/skein_link/donate"><img alt="Поддержать проект" src="https://img.shields.io/badge/%D0%9F%D0%BE%D0%B4%D0%B4%D0%B5%D1%80%D0%B6%D0%B0%D1%82%D1%8C%20%D0%BF%D1%80%D0%BE%D0%B5%D0%BA%D1%82-C4263E?style=for-the-badge"></a>
</p>

---

## Русский

Skein Link связывает Android и Mac. Скопировали ссылку на телефоне – вставьте её на Mac. Нужен файл с компьютера – отправьте его на телефон прямо из Skein Link.

[📦 Установка](#как-начать) · [🌐 Свой сервер](#как-связать-устройства-через-интернет)

### Что можно делать

- **Буфер обмена.** Копируйте текст и картинки на одном устройстве и вставляйте их на другом.
- **Файлы и фото.** Отправляйте файлы в обе стороны, держите одну папку на обоих устройствах и смотрите фотографии и файлы с телефона на Mac.
- **Уведомления.** Читайте уведомления с телефона на Mac и отвечайте прямо из них, если в уведомлении есть кнопка ответа.
- **Экран и управление.** Смотрите экран телефона на Mac или экран Mac на телефоне. Можно управлять Android с Mac, а телефон использовать как пульт для Mac.
- **Календарь, контакты и сообщения.** Синхронизируйте календарь и смотрите контакты и сообщения с телефона на Mac.

### Как начать

1. Откройте [страницу релизов](https://github.com/Freed3310/skein-link-releases/releases) и скачайте APK и DMG из одного релиза.
2. **На Mac** откройте `Skein-Link-macOS.dmg`, перетащите Skein Link в «Программы» и запустите его оттуда. Подойдёт Mac на Intel или Apple Silicon с macOS 13 или новее.
3. **На Android** откройте `Skein-Link-Android.apk`. Если телефон попросит разрешить установку из браузера или файлового менеджера, подтвердите её для того приложения, в котором открыли APK. Нужен Android 12L или новее.
4. Подключите Mac и телефон к одному Wi‑Fi. Откройте QR-код в Skein Link на Mac и отсканируйте его через Skein Link на Android. Сравните коды на двух экранах. Если они совпадают, подтвердите подключение на обоих устройствах.

> DMG подписан сертификатом Apple Development. Если при первом запуске Mac покажет предупреждение, посмотрите, что оно означает. [Справка Apple](https://support.apple.com/ru-ru/102445)

### Как связать устройства через интернет

Допустим, Mac остался дома на Wi‑Fi, а телефон у вас с собой и подключён к мобильной сети. Тут пригодится relay – небольшая программа на вашем сервере. Mac и телефон подключаются к ней через интернет. Она пересылает зашифрованные данные, пока оба устройства онлайн.

<a name="relay-setup-ru"></a>

#### Подготовьте сервер

1. Возьмите VDS – виртуальный сервер в интернете. Для команд ниже подойдёт Ubuntu 24.04 с публичным IPv4. Вам нужен вход по SSH и возможность запускать команды через `sudo`.
2. Придумайте имя для сервера, например `relay.example.com`. В настройках вашего домена создайте запись типа `A`, которая связывает это имя с IP сервера.
3. Откройте входящие порты **58000/TCP** для relay и **80/TCP** для сертификата. Проверьте настройки и у провайдера, и на самом сервере. Оставьте порт 80 свободным, чтобы Certbot мог получить и продлевать сертификат. [Как Certbot использует порт 80](https://eff-certbot.readthedocs.io/en/stable/using.html#standalone)
4. Скачайте `Skein-Link-Relay.zip` из того же релиза и скопируйте его через SFTP в домашнюю папку на сервере. Дальше выполните [команды для Ubuntu](#ubuntu).

#### Добавьте сервер в Skein Link

1. Пока Mac и телефон подключены друг к другу, откройте **Настройки → Устройства и подключение** на Mac или **Настройки → Подключение** на Android.
2. На обоих устройствах включите **При отсутствии общего Wi-Fi синхронизироваться через мобильный интернет**. Под переключателем появится **Свой relay**.
3. Впишите имя сервера и порт, например `relay.example.com:58000`. Нажмите **Проверить**, потом **Сохранить**. Skein Link сам отправит адрес на второе устройство.
4. Убедитесь, что адрес появился на обоих устройствах. Отключите USB-кабель между Mac и телефоном, подключите их к разным сетям и попробуйте отправить небольшой файл.

Если **Проверить** выдаёт ошибку, посмотрите, указывает ли имя на нужный IP, открыт ли порт 58000 и действует ли сертификат. Имя сервера в сертификате и в приложении должно совпадать.

Чтобы временно отключить relay, выключите синхронизацию через мобильный интернет. Чтобы удалить адрес, сотрите его в поле **Свой relay** и нажмите **Сохранить**, пока устройства ещё на связи.

---

## English

Skein Link connects your Android phone and Mac. Copy a link on your phone and paste it on your Mac. Need a file from your Mac? Send it to your phone right from Skein Link.

[📦 Installation](#get-started) · [🌐 Your own server](#connect-over-the-internet)

<a href="https://boosty.to/skein_link/donate"><img alt="Support the project" src="https://img.shields.io/badge/Support%20the%20project-C4263E?style=for-the-badge"></a>

### What you can do

- **Clipboard.** Copy text and pictures on one device and paste them on the other.
- **Files and photos.** Send files both ways, keep a folder in sync, and browse your phone’s photos and files on your Mac.
- **Notifications.** Read Android notifications on your Mac and reply from them when a reply button is available.
- **Screen sharing and controls.** Show your phone’s screen on your Mac or your Mac’s screen on your phone. Control Android from your Mac, or use your phone as a Mac remote.
- **Calendar, contacts, and messages.** Sync your calendar and see your phone’s contacts and messages on your Mac.

### Get started

1. Open the [releases page](https://github.com/Freed3310/skein-link-releases/releases) and download the APK and DMG from the same release.
2. **On your Mac**, open `Skein-Link-macOS.dmg`, drag Skein Link to Applications, and open it from there. It runs on Intel and Apple Silicon Macs with macOS 13 or later.
3. **On Android**, open `Skein-Link-Android.apk`. If your phone asks for permission to install from your browser or file manager, allow it for the app you opened the APK with. You’ll need Android 12L or later.
4. Connect your Mac and phone to the same Wi‑Fi. Open the QR code in Skein Link on your Mac and scan it with Skein Link on Android. Compare the codes on the two screens. If they match, confirm on both devices.

> The DMG is signed with an Apple Development certificate. If your Mac shows an alert the first time you open the app, look up what it means. [Apple Support](https://support.apple.com/en-us/102445)

### Connect over the internet

Say your Mac is at home on Wi‑Fi, and you’re out with your phone on mobile data. A relay is a small program you can run on your own server. Both devices connect to it over the internet. It passes encrypted data between them while they’re both online.

<a name="relay-setup-en"></a>

#### Set up the server

1. Get a VPS, a virtual server on the internet. The steps below use Ubuntu 24.04 with a public IPv4 address. You’ll need to connect over SSH and run commands with `sudo`.
2. Pick a name for your server, such as `relay.example.com`. In your domain’s DNS settings, add an `A` record that points that name to the server’s IP address.
3. Open **58000/TCP** for the relay and **80/TCP** for the certificate. Check the firewall at your hosting provider and on the server itself. Keep port 80 free so Certbot can get and renew the certificate. [How Certbot uses port 80](https://eff-certbot.readthedocs.io/en/stable/using.html#standalone)
4. Download `Skein-Link-Relay.zip` from the same release and copy it to your home folder on the server over SFTP. Then follow the [Ubuntu commands](#ubuntu).

#### Add the server in Skein Link

1. While your Mac and phone are connected, open **Settings → Devices and connection** on your Mac or **Settings → Connection** on Android.
2. On both devices, turn on **Sync over mobile internet when no shared Wi-Fi is available**. **Own relay** will appear below the switch.
3. Enter your server’s name and port, such as `relay.example.com:58000`. Click **Check**, then **Save**. Skein Link sends the address to the other device for you.
4. Check that the address appears on both devices. Unplug any USB cable between your Mac and phone, put them on different networks, and try sending a small file.

If **Check** shows an error, make sure the name points to the right IP, port 58000 is open, and the certificate is still valid. The server name in your certificate and in the app must match.

To pause the relay, turn off syncing over mobile internet. To remove the address, clear **Own relay** and click **Save** while the devices are still connected.

---

## Ubuntu

Подключитесь к серверу по SSH и выполните все команды в одном окне.

Connect to your server over SSH and run all the commands in the same window.

<details>
<summary><strong>1. Установите relay и получите сертификат · Install the relay and get a certificate</strong></summary>

Замените `relay.example.com` на имя своего сервера.

Replace `relay.example.com` with your own server name.

```bash
RELAY_HOST=relay.example.com

sudo apt update
sudo apt install -y openjdk-17-jre-headless certbot openssl unzip
sudo certbot certonly --standalone --cert-name "$RELAY_HOST" -d "$RELAY_HOST"

getent passwd skeinlink-relay >/dev/null ||
  sudo useradd --system --user-group --no-create-home \
    --shell /usr/sbin/nologin skeinlink-relay
sudo install -d -m 0755 /opt/skeinlink-relay
sudo unzip -q "$HOME/Skein-Link-Relay.zip" -d /opt/skeinlink-relay
sudo chmod 0755 /opt/skeinlink-relay/cloud-relay-0.1.0/bin/cloud-relay
sudo install -d -m 0750 -o root -g skeinlink-relay /etc/skeinlink-relay
printf '%s\n' "$RELAY_HOST" | sudo tee /etc/skeinlink-relay/hostname >/dev/null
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
ExecStart=/opt/skeinlink-relay/cloud-relay-0.1.0/bin/cloud-relay 58000
Restart=on-failure
RestartSec=3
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
