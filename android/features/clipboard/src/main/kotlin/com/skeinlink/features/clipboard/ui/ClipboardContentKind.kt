package com.skeinlink.features.clipboard.ui

import android.util.JsonReader
import android.util.JsonToken
import android.util.Patterns
import com.skeinlink.features.clipboard.R
import java.io.StringReader
import java.net.URI

internal enum class ClipboardContentKind(
    val label: Int,
) {
    TEXT(R.string.clipboard_history_text),
    IMAGE(R.string.clipboard_history_image),
    LINK(R.string.clipboard_history_link),
    EMAIL(R.string.clipboard_history_email),
    CODE(R.string.clipboard_history_code),
    VERIFICATION_CODE(R.string.clipboard_history_verification_code),
    ;

    companion object {
        private const val MAX_LINK_LENGTH = 16_384
        private const val MAX_JSON_LENGTH = 65_536
        private const val CODE_SAMPLE_LENGTH = 8_192
        private val bareCode = Regex("[0-9]{6}")
        private val verificationText =
            Regex(
                "(?iu)(?:код\\s+(?:подтверждения|проверки|входа)|verification\\s+code|" +
                    "one[ -]?time\\s+code|otp)[:\\s]+[0-9]{4,8}\\b",
            )

        fun classify(
            text: String,
            isImage: Boolean = false,
        ): ClipboardContentKind {
            val value = text.trim()
            return when {
                isImage -> IMAGE
                isEmail(value) -> EMAIL
                isLink(value) -> LINK
                isCode(value) -> CODE
                bareCode.matches(value) || verificationText.containsMatchIn(value) -> VERIFICATION_CODE
                else -> TEXT
            }
        }

        private fun isEmail(value: String): Boolean =
            value.length <= MAX_LINK_LENGTH && Patterns.EMAIL_ADDRESS.matcher(value).matches()

        private fun isLink(value: String): Boolean {
            if (value.isEmpty() || value.length > MAX_LINK_LENGTH || value.any(Char::isWhitespace)) return false
            return runCatching {
                val uri = URI(value)
                when (uri.scheme?.lowercase()) {
                    "http", "https", "ftp" -> !uri.host.isNullOrBlank()
                    "mailto" -> uri.schemeSpecificPart.contains('@')
                    null -> Patterns.WEB_URL.matcher(value).matches()
                    else -> false
                }
            }.getOrDefault(false)
        }

        private fun isCode(value: String): Boolean {
            if (value.isEmpty()) return false
            val fenced = value.startsWith("```") && value.endsWith("```") && '\n' in value
            val sample = value.take(CODE_SAMPLE_LENGTH)
            return fenced || isJson(value) || codePatterns.any { it.containsMatchIn(sample) }
        }

        private fun isJson(value: String): Boolean {
            if (value.length > MAX_JSON_LENGTH || value.firstOrNull() !in listOf('{', '[')) return false
            return runCatching {
                JsonReader(StringReader(value)).use { reader ->
                    reader.isLenient = false
                    reader.skipValue()
                    reader.peek() == JsonToken.END_DOCUMENT
                }
            }.getOrDefault(false)
        }

        @Suppress("MaxLineLength")
        private val codePatterns =
            listOf(
                """\A#!\s*/(?:usr|bin|opt)/[^\n]+\n""",
                """(?m)^\s*(?:(?:public|private|protected|internal|static|export|async|suspend|override)\s+)*(?:func|fun|function|def)\s+[\w${'$'}]+\s*\(""",
                """(?m)^\s*(?:(?:public|private|export|data|sealed|open|final)\s+)*(?:class|struct|enum|interface|object|protocol|extension)\s+\w+[^\n]*[{:](?:\s|${'$'})""",
                """(?m)^\s*(?:(?:public|private|export|static)\s+)*(?:const|let|var|val)\s+[\w${'$'}]+(?:\s*:\s*[^=\n]+)?\s*=""",
                """(?m)^\s*(?:from\s+\w+(?:\.\w+)*\s+import\s+[\w*, ]+|import\s+(?:[\w.*]+(?:\s+as\s+\w+)?|[\w{},* ]+\s+from\s+['\"][^'\"]+['\"]|['\"][^'\"]+['\"]))\s*;?\s*${'$'}""",
                """(?m)^\s*#\s*(?:include\s*[<\"]|define\s+\w+\s+)""",
                """(?m)^\s*(?:(?:public|private|static|final)\s+)*(?:void|int|float|double|bool|boolean|string|String)\s+\w+\s*\([^\n]*\)\s*\{""",
                """\A(?:[\w${'$'}]+\.)*[\w${'$'}]+\s*\([^\n]*(?:['\"]|\{|\[)[\s\S]*\)\s*;?\z""",
                """(?m)^\s*(?:if|for|while|switch|catch)\s*\([^\n]+\)\s*\{""",
                """(?m)^\s*(?:if|for|while|elif|with)\s+[^\n]+:\s*(?:\n|${'$'})""",
                """(?s)\A\s*(?:<!DOCTYPE\s+html[^>]*>\s*)?<([A-Za-z][\w:-]*)(?:\s[^>]*)?>.*</\1\s*>\s*\z""",
                """(?s)\A\s*<[A-Za-z][\w:-]*(?:\s[^>]*)?/\s*>\s*\z""",
                """(?s)\A\s*[.#][\w-]+[^{}]*\{\s*[\w-]+\s*:[^{}]+;\s*\}\s*\z""",
                """(?is)\A\s*(?:SELECT\s+(?:\*|[\w., ]+)\s+FROM\s+\w+[^\n]*;|INSERT\s+INTO\s+\w+\s*[\s\S]+\bVALUES\s*\(|UPDATE\s+\w+\s+SET\s+\w+\s*=|DELETE\s+FROM\s+\w+\s+WHERE\s+|CREATE\s+TABLE\s+\w+\s*\()""",
                """(?m)^\s*(?:curl\s+(?:-\S+\s+)*(?:https?://|['\"]https?://)|git\s+(?:status|diff|log|clone|checkout|commit|push|pull)\b|(?:npm|pnpm|yarn)\s+(?:run|install|add|test|build)\b)""",
            ).map(::Regex)
    }
}
