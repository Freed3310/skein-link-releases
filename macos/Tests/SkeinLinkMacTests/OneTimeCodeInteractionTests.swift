import AppKit
import XCTest
@testable import SkeinLinkMac

final class OneTimeCodeInteractionTests: XCTestCase {
    private func entry(_ text: String, isOneTimeCode: Bool = false) -> ClipboardHistoryEntry {
        ClipboardHistoryEntry(eventId: "type:test", text: text, timestamp: 1, source: .local, isOneTimeCode: isOneTimeCode)
    }

    func testWholeLinksAreDetectedWithoutClassifyingSurroundingTextAsLink() {
        for value in ["https://example.com/path?q=1#top", " HTTP://example.com \n", "www.example.com", "example.com", "https://пример.рф/страница", "mailto:name@example.com"] {
            XCTAssertEqual(entry(value).contentKind, .link, value)
            XCTAssertEqual(entry(value).text, value)
        }
        for value in ["Посмотри https://example.com", "https://example.com\nhttps://another.example", "https://", "README.swift"] {
            XCTAssertEqual(entry(value).contentKind, .text, value)
        }
    }

    func testWholeEmailAddressesHaveASeparateLabel() {
        for value in ["name@example.com", " first.last+tag@example.co.uk ", "NAME@EXAMPLE.COM"] {
            XCTAssertEqual(entry(value).contentKind, .email, value)
            XCTAssertEqual(entry(value).text, value)
        }
        for value in ["Write to name@example.com", "name@example.com and other@example.com", "name@", "name @example.com"] {
            XCTAssertEqual(entry(value).contentKind, .text, value)
        }
        XCTAssertEqual(entry("mailto:name@example.com").contentKind, .link)
    }

    func testProgramCodeIsRecognizedAcrossCommonSyntaxes() {
        let samples = [
            "```swift\nlet count = 1\n```",
            "#!/bin/bash\necho hello",
            "{\"enabled\": true, \"count\": 3}", "[1, 2, 3]",
            "func greet() { print(\"Hello\") }", "fun greet() { println(\"Hello\") }",
            "async def greet():\n    return 1", "class Example:\n    pass",
            "const greet = () => 1;", "val count: Int = 1",
            "from pathlib import Path", "import Foundation", "import { useState } from 'react';",
            "#include <stdio.h>", "public void greet() { }",
            "console.log(\"hello\");", "print(\"Привет\")",
            "if (ready) { run(); }", "for item in items:\n    print(item)",
            "<div>Hello</div>", "<img src=\"photo.png\" />", ".card { color: red; }",
            "SELECT id FROM users;", "INSERT INTO users (id) VALUES (1);",
            "UPDATE users SET name = 'Alice';", "DELETE FROM users WHERE id = 1;",
            "CREATE TABLE users (id INT);", "curl -I https://example.com", "git status",
        ]
        for value in samples { XCTAssertEqual(entry(value).contentKind, .code, value) }
    }

    func testPlainTextNumbersAndProseStayText() {
        for value in ["", "Привет!", "2026", "123456", "Задача: собрать макет.", "Текст\nс новой строкой", "Встреча (15:00)", "class tomorrow", "SELECT a date from the calendar", "import contacts from CSV", "{важная заметка}", "true", "42"] {
            XCTAssertEqual(entry(value).contentKind, .text, value)
        }
    }

    func testImageAndKnownVerificationCodeTakePriority() {
        let image = ClipboardHistoryEntry(eventId: "image", timestamp: 1, source: .remote, imagePreview: Data(), imageFileName: "fixture.bin", imageMimeType: "image/png", imageDigest: "fixture")
        XCTAssertEqual(image.contentKind, .image)
        XCTAssertEqual(entry("123456", isOneTimeCode: true).contentKind, .verificationCode)
        XCTAssertEqual(entry("https://example.com", isOneTimeCode: true).contentKind, .verificationCode)
    }

    func testClassificationDoesNotChangeStoredPayloadOrCodeSensitivity() throws {
        var original = entry(" \nlet token = \"example\";\n ")
        original.pinnedAt = 123
        let encoder = JSONEncoder()
        encoder.outputFormatting = .sortedKeys
        let before = try encoder.encode(original)
        XCTAssertEqual(original.contentKind, .code)
        XCTAssertEqual(original.displayText(revealed: false), original.text)
        XCTAssertFalse(original.isOneTimeCode == true)
        XCTAssertEqual(try encoder.encode(original), before)
        let decoded = try JSONDecoder().decode(ClipboardHistoryEntry.self, from: before)
        XCTAssertEqual(decoded, original)
        XCTAssertEqual(decoded.contentKind, .code)
        XCTAssertEqual(decoded.pinnedAt, 123)
        let legacy = Data(#"{"eventId":"old","text":"https://example.com","timestamp":1,"source":"local"}"#.utf8)
        XCTAssertEqual(try JSONDecoder().decode(ClipboardHistoryEntry.self, from: legacy).contentKind, .link)
    }

    func testCodeIsMaskedUntilRevealed() {
        let entry = ClipboardHistoryEntry(
            eventId: "otp:test", text: "731294", timestamp: 1,
            source: .remote, isOneTimeCode: true
        )
        XCTAssertEqual(entry.displayText(revealed: false), "••••••")
        XCTAssertEqual(entry.displayText(revealed: true), "731294")
    }

    func testOldHistoryEntryWithoutSensitivityFlagStillDecodes() throws {
        let json = Data(#"{"eventId":"old","text":"ordinary","timestamp":1,"source":"local"}"#.utf8)
        let entry = try JSONDecoder().decode(ClipboardHistoryEntry.self, from: json)
        XCTAssertNil(entry.isOneTimeCode)
        XCTAssertEqual(entry.displayText(revealed: false), "ordinary")
    }

    @MainActor
    func testCodeIsCopiedWithoutEnteringClipboardSync() async {
        let pasteboard = NSPasteboard(name: NSPasteboard.Name("skeinlink-otp-test-\(UUID().uuidString)"))
        let watcher = ClipboardWatcher(pasteboard: pasteboard)
        var localChanges = 0
        watcher.onLocalChange = { _ in localChanges += 1 }

        XCTAssertTrue(watcher.copySensitiveText("731294"))
        XCTAssertEqual(pasteboard.string(forType: .string), "731294")
        let asyncContent1 = await watcher.currentContent
        XCTAssertNil(asyncContent1)
        XCTAssertEqual(localChanges, 0)
        pasteboard.releaseGlobally()
    }
}
