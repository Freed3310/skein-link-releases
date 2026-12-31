import XCTest

final class LocalizationTests: XCTestCase {
    private var sourceRoot: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .appendingPathComponent("Sources/SkeinLinkMac")
    }

    private func entries(_ language: String, file: String = "Localizable.strings") throws -> [(key: String, value: String)] {
        let url = sourceRoot.appendingPathComponent("\(language).lproj/\(file)")
        let text = try String(contentsOf: url, encoding: .utf8)
        return text.split(separator: "\n").compactMap { line in
            let line = line.trimmingCharacters(in: .whitespaces)
            guard line.hasPrefix("\""), line.hasSuffix("\";") else { return nil }
            guard let separator = line.range(of: "\" = \"") else { return nil }
            let key = String(line[line.index(after: line.startIndex)..<separator.lowerBound])
            let value = String(line[separator.upperBound..<line.index(line.endIndex, offsetBy: -2)])
            return (key, value)
        }
    }

    func testNoKeyIsDefinedTwiceWithDifferentValues() throws {
        for language in ["en", "ru"] {
            var seen: [String: String] = [:]
            for entry in try entries(language) {
                if let previous = seen[entry.key] {
                    XCTAssertEqual(
                        previous,
                        entry.value,
                        "\(language).lproj: ключ «\(entry.key)» объявлен дважды с разными значениями — "
                            + "видимым останется последний"
                    )
                }
                seen[entry.key] = entry.value
            }
        }
    }

    func testEnglishAndRussianCoverTheSameKeys() throws {
        let english = Set(try entries("en").map(\.key))
        let russian = Set(try entries("ru").map(\.key))
        XCTAssertEqual(english.subtracting(russian), [], "нет русского перевода")
        XCTAssertEqual(russian.subtracting(english), [], "лишние ключи в русском файле")
    }

    func testDeviceReferencesUseAndroidInBothLanguages() throws {
        let oldNames = "(?i)\\bphone\\b|телефон[а-яё]*|андроид[а-яё]*"
        for language in ["en", "ru"] {
            for file in ["Localizable.strings", "InfoPlist.strings"] {
                for entry in try entries(language, file: file) {
                    XCTAssertNil(
                        entry.value.range(of: oldNames, options: .regularExpression),
                        "\(language)/\(file): «\(entry.key)» использует прежнее название устройства"
                    )
                    XCTAssertFalse(entry.value.contains("Android Android"), "\(language)/\(file): «\(entry.key)»")
                }
            }
        }
        for (key, value) in Bundle.main.infoDictionary ?? [:] where key.hasSuffix("UsageDescription") {
            let text = try XCTUnwrap(value as? String)
            XCTAssertNil(text.range(of: oldNames, options: .regularExpression), key)
            XCTAssertFalse(text.contains("Android Android"), key)
        }
    }

    func testFindPhoneStatesHaveRussianTranslations() throws {
        let translations = [
            "Find Android": "Найти Android",
            "Play a sound on your Android": "Воспроизвести звук на Android",
            "Stop Android search": "Остановить поиск Android",
            "Android is ringing": "Android воспроизводит звук",
        ]
        for language in ["en", "ru"] {
            let bundle = try XCTUnwrap(Bundle(path: sourceRoot.appendingPathComponent("\(language).lproj").path))
            for (key, russian) in translations {
                XCTAssertEqual(
                    bundle.localizedString(forKey: key, value: nil, table: nil),
                    language == "ru" ? russian : key
                )
            }
        }
    }

    func testLinkHandoffHasRussianTranslations() throws {
        let russian = Dictionary(try entries("ru").map { ($0.key, $0.value) }, uniquingKeysWith: { first, _ in first })
        let keys = [
            "Send link to Android",
            "Open a web page on your Android",
            "Only HTTP and HTTPS links can be sent",
            "Sending a link requires an active connection",
            "Could not send the link",
            "Connect to Android and try again",
            "OK",
        ]
        for key in keys {
            let translation = try XCTUnwrap(russian[key], "нет русского перевода для «\(key)»")
            XCTAssertNotEqual(translation, key, "не переведено: «\(key)»")
        }
    }

    func testRelayLinksAndPairingFormatMatchTheirDestinations() throws {
        let repo = sourceRoot.deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let readme = try String(contentsOf: repo.appendingPathComponent("README.md"), encoding: .utf8)
        for language in ["en", "ru"] {
            let bundle = try XCTUnwrap(Bundle(path: sourceRoot.appendingPathComponent("\(language).lproj").path))
            let anchor = bundle.localizedString(forKey: "relay-guide-anchor", value: nil, table: nil)
            XCTAssertEqual(anchor, "relay-setup-\(language)")
            XCTAssertTrue(readme.contains("<a name=\"\(anchor)\"></a>"))
            let format = bundle.localizedString(forKey: "Paired %@ · %@", value: nil, table: nil)
            let prefix = language == "en" ? "Paired" : "Связано с"
            XCTAssertEqual(String(format: format, "2026-12-31", "USB"), "\(prefix) 2026-12-31 · USB")
        }
    }

    func testEveryEnglishValueRepeatsItsKeyUnlessDeliberatelyReworded() throws {
        let reworded: Set<String> = [
            "Paired %@ · %@",
            "relay-guide-anchor",
            "File transfer requires an active LAN connection",
            "Remote control requires a LAN connection",
            "File browser requires a LAN connection",
            "Clipboard page",
            "Recent clipboard entries",
            "Clipboard from device %@",
        ]
        for entry in try entries("en") where !reworded.contains(entry.key) {
            XCTAssertEqual(entry.key, entry.value, "en.lproj: значение разошлось с ключом")
        }
    }

    func testRussianItemCountAgreesWithTheNumber() throws {
        let bundle = try XCTUnwrap(Bundle(path: sourceRoot.appendingPathComponent("ru.lproj").path))
        let counted = { (count: Int64) in
            String(localized: "\(count) items · \(Int64(0)) selected", bundle: bundle, locale: Locale(identifier: "ru_RU"))
        }
        XCTAssertEqual(counted(1), "1 объект · выбрано: 0")
        XCTAssertEqual(counted(2), "2 объекта · выбрано: 0")
        XCTAssertEqual(counted(5), "5 объектов · выбрано: 0")
        XCTAssertEqual(counted(21), "21 объект · выбрано: 0")
    }

    func testRussianTextUsesTypographicEllipsis() throws {
        for language in ["en", "ru"] {
            for entry in try entries(language) {
                XCTAssertFalse(entry.value.contains("..."), "\(language).lproj: «\(entry.value)» — три точки вместо «…»")
            }
        }
    }
}
