# Как предложить изменение / Contributing

Сначала проверьте открытые задачи. Для сообщения об ошибке укажите версию Skein Link, ОС обоих устройств, тип подключения, шаги, ожидаемый и фактический результат. Об уязвимостях сообщайте по [закрытому каналу](SECURITY.md).

## Подготовка изменений

1. Создайте ветку в своём форке. Сохраните структуру [исходников](README.md#сборка-из-исходников), включая лицензии в корне.
2. Ограничьте pull request одной задачей. Если меняете формат сообщений, проверьте совместимость Android, macOS, Windows и затронутых версий relay. Опишите, что произойдёт при обновлении только одного устройства.
3. Проверьте затронутые модули. Для исправления ошибки добавьте тест, который воспроизводит её. В pull request перечислите команды, версии ОС, результаты и то, что проверить не удалось.
4. Используйте вымышленные данные. Уберите ключи, QR-коды, адреса серверов, уведомления и личные файлы из примеров, журналов и снимков экрана. Не добавляйте подписанные сборки и файлы с паролями.

## Права на код

Предлагайте только код и материалы, на передачу которых у вас есть права. Для своего вклада укажите согласие на [AGPL версии 3](LICENSE) и, где применимо, на [дополнительное разрешение](EXCEPTION.txt) для Android и Windows. Оно не распространяется на macOS и relay.

Для стороннего кода укажите источник, версию, лицензию и внесённые изменения. Сохраните авторские уведомления. При изменении зависимостей обновите [NOTICE](NOTICE), [тексты лицензий](licenses/) и [SBOM](SBOM.cdx.json). Обсудите новые закрытые зависимости до отправки кода.

## English

Check open issues first. For bugs, include the Skein Link version, both operating systems, connection type, steps, expected behavior and actual result. Report vulnerabilities [privately](SECURITY.md).

1. Work on a branch in your fork. Keep the [source layout](README.md#building-from-source) and the license files at the root.
2. Keep each pull request focused on one change. For protocol changes, check Android, macOS, Windows and affected relay versions. Describe what happens when only one device upgrades.
3. Test the affected modules. Include a regression test for bug fixes. List commands, OS versions, results and any checks you could not run.
4. Use synthetic data. Remove keys, QR codes, server addresses, notifications and personal files from examples, logs and screenshots. Keep signed builds and password files out of the repository.

Submit only material you are entitled to contribute. For your own contribution, state your agreement to [AGPL version 3 only](LICENSE) and, where applicable, the [additional permission](EXCEPTION.txt) for Android and Windows. That permission does not apply to macOS or the relay.

Identify the source, version, license and modifications of third-party code. Preserve attribution. For dependency changes, update [NOTICE](NOTICE), [license texts](licenses/) and the [SBOM](SBOM.cdx.json). Discuss new proprietary dependencies before submitting code.
