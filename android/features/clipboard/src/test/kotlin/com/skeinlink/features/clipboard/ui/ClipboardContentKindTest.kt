package com.skeinlink.features.clipboard.ui

import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ClipboardContentKindTest {
    @Test
    fun `links require the whole value and a supported scheme`() {
        listOf(
            "https://example.com/a?q=1",
            " http://example.com ",
            "ftp://example.com/a",
            "mailto:test@example.com",
            "www.example.com",
        ).forEach { assertEquals(it, ClipboardContentKind.LINK, ClipboardContentKind.classify(it)) }
        listOf("Visit https://example.com", "file:///Users/test/a", "https://", "https://exa mple.com")
            .forEach { assertEquals(it, ClipboardContentKind.TEXT, ClipboardContentKind.classify(it)) }
    }

    @Test
    fun `whole email addresses have a distinct label while mailto stays a link`() {
        listOf("name@example.com", " first.last+tag@example.co.uk ", "NAME@EXAMPLE.COM")
            .forEach { assertEquals(it, ClipboardContentKind.EMAIL, ClipboardContentKind.classify(it)) }
        listOf("Write to name@example.com", "name@example.com and other@example.com", "name@", "name @example.com")
            .forEach { assertEquals(it, ClipboardContentKind.TEXT, ClipboardContentKind.classify(it)) }
        assertEquals(ClipboardContentKind.LINK, ClipboardContentKind.classify("mailto:name@example.com"))
        assertEquals(ClipboardContentKind.IMAGE, ClipboardContentKind.classify("name@example.com", isImage = true))
    }

    @Test
    fun `source syntax matches Mac classification without executing it`() {
        listOf(
            "fun greet() { println(\"hi\") }",
            "def greet():\n    return 1",
            "const result = 3;",
            "import Foundation",
            "{\"ok\":true,\"value\":123456}",
            "[1,2,3]",
            "<p>Hello</p>",
            ".card { color: red; }",
            "SELECT * FROM pages;",
            "curl https://example.com",
            "```\nanything\n```",
        ).forEach { assertEquals(it, ClipboardContentKind.CODE, ClipboardContentKind.classify(it)) }
    }

    @Test
    fun `ordinary prose and invalid JSON remain text`() {
        listOf("Call me tomorrow", "Привет, как дела?", "{bad JSON}", "[1,2,]", "123", "2026-10-05", "+79991234567")
            .forEach { assertEquals(it, ClipboardContentKind.TEXT, ClipboardContentKind.classify(it)) }
    }

    @Test
    fun `verification labels do not override images links or source code`() {
        listOf("123456", "Код подтверждения: 8452", "Verification code: 943211")
            .forEach { assertEquals(it, ClipboardContentKind.VERIFICATION_CODE, ClipboardContentKind.classify(it)) }
        assertEquals(ClipboardContentKind.IMAGE, ClipboardContentKind.classify("123456", isImage = true))
        assertEquals(ClipboardContentKind.LINK, ClipboardContentKind.classify("https://example.com/123456"))
        assertEquals(ClipboardContentKind.CODE, ClipboardContentKind.classify("let otp = 123456"))
    }

    @Test
    fun `oversized prose is bounded and not misclassified`() {
        assertEquals(ClipboardContentKind.TEXT, ClipboardContentKind.classify("обычный текст ".repeat(10_000)))
    }
}
