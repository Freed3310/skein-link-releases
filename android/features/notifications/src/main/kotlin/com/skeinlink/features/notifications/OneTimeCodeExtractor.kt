package com.skeinlink.features.notifications

private const val MAX_MARKER_DISTANCE = 40

object OneTimeCodeExtractor {
    private val tokenPattern =
        Regex("(?i)(?<![\\p{L}0-9_-])([0-9]{2,4} [0-9]{2,4}|[A-Z0-9]+(?:-[A-Z0-9]+)?)(?![\\p{L}0-9_-])")
    private val issueKeyPattern = Regex("[A-Z][A-Z0-9]+-[0-9]+")
    private val urlPattern = Regex("(?i)https?://[^\\s<>]+")
    private val markerPattern =
        Regex(
            "(?iu)(?<![\\p{L}_])(?:код(?:а|ы|ом|у|е|ов|ами|ах)?" +
                "(?:[ \\t]+(?:подтверждения|проверки|входа|авторизации))?|" +
                "(?:одноразовый|проверочный)[ \\t]+код|пин(?:-код)?|" +
                "(?:(?:verification|confirmation|authentication|one[ -]time|security|sign[ -]in)[ \\t]+)?" +
                "(?:codes?|passcode|pin|otp))(?![\\p{L}_])",
        )
    private val codeSeparatorPattern = Regex("(?iu)[ \\t:#*()\\[\\].=–—-]*(?:(?:is|это)[ \\t]+)?[#* \\t]*")
    private val excludedContextPattern =
        Regex(
            "(?iu)(?<!\\p{L})(?:промо\\p{L}*|скидк\\p{L}*|купон\\p{L}*|" +
                "акци\\p{L}*|реферал\\p{L}*|promo\\p{L}*|promotion|discount|" +
                "coupon|voucher|referral|sale|deal)(?!\\p{L})",
        )
    private val nonVerificationCodePattern =
        Regex(
            "(?iu)(?<!\\p{L})(?:код(?:а|ы)?\\s+(?:заказа|товара|доставки|брон\\p{L}*|" +
                "отслеживания|ошибки)|(?:order|product|tracking|shipping|booking|error)\\s+codes?)(?!\\p{L})",
        )
    private val nonVerificationTopicPattern =
        Regex(
            "(?iu)(?<!\\p{L})(?:заказ\\p{L}*|товар\\p{L}*|доставк\\p{L}*|" +
                "ошибк\\p{L}*|order|product|shipping|error)(?!\\p{L})",
        )
    private val verificationContextPattern =
        Regex(
            "(?iu)(?<!\\p{L})(?:подтверждени\\p{L}*|одноразов\\p{L}*|авторизаци\\p{L}*|" +
                "verification|confirmation|authenticate|authentication|otp|one[ -]?time)(?!\\p{L})",
        )

    fun extract(vararg textParts: String): String? = extract(allowBareToken = true, textParts = textParts)

    fun extractNotification(
        title: String,
        body: String,
    ): String? = extract(allowBareToken = false, textParts = arrayOf(title, body))

    private fun extract(
        allowBareToken: Boolean,
        textParts: Array<out String>,
    ): String? {
        val parts = textParts.filter(String::isNotBlank).map(String::trim)
        val separator = if (parts.size == 2 && tokenOnlyPattern.matches(parts.last())) " " else "\n"
        val text = parts.joinToString(separator)
        return if (text.isEmpty() || isExcludedContext(text)) {
            null
        } else {
            extractFromText(urlPattern.replace(text, "…"), allowBareToken)
        }
    }

    private fun isExcludedContext(text: String): Boolean {
        val explicitExclusion =
            excludedContextPattern.containsMatchIn(text) || nonVerificationCodePattern.containsMatchIn(text)
        val ambiguousTopic =
            nonVerificationTopicPattern.containsMatchIn(text) && !verificationContextPattern.containsMatchIn(text)
        return explicitExclusion || ambiguousTopic
    }

    private fun extractFromText(
        text: String,
        allowBareToken: Boolean,
    ): String? {
        val candidates =
            tokenPattern
                .findAll(text)
                .mapNotNull { match ->
                    val token = match.groupValues[1]
                    if (issueKeyPattern.matches(token)) return@mapNotNull null
                    val normalized =
                        token
                            .filterNot(Char::isWhitespace)
                            .replace("-", "")
                            .uppercase()
                    normalized.takeIf(::isValidCode)?.let { Candidate(it, match.range) }
                }.toList()
        if (candidates.isEmpty()) return null

        return if (allowBareToken && candidates.size == 1 && tokenOnlyPattern.matches(text)) {
            candidates.single().code
        } else {
            val markers = markerPattern.findAll(text).map(MatchResult::range).toList()
            candidates
                .mapNotNull { candidate ->
                    markers
                        .mapNotNull { marker -> matchMarker(text, candidate, marker) }
                        .minByOrNull(CandidateMatch::score)
                }.minByOrNull(CandidateMatch::score)
                ?.first
                ?.code
        }
    }

    fun isValidCode(code: String): Boolean =
        code.length in 4..8 &&
            code.any(Char::isDigit) &&
            code.all { it in 'A'..'Z' || it.isDigit() }

    private val tokenOnlyPattern = Regex("(?i)^[#*()\\[\\].: -]*[A-Z0-9](?:[ -]?[A-Z0-9]){3,7}[#*()\\[\\].: -]*$")

    private fun matchMarker(
        text: String,
        candidate: Candidate,
        marker: IntRange,
    ): CandidateMatch? {
        val range = candidate.range
        val beforeMarker = range.last < marker.first
        val gap =
            when {
                beforeMarker -> range.last + 1 until marker.first
                marker.last < range.first -> marker.last + 1 until range.first
                else -> return null
            }
        return if (gap.count() <= MAX_MARKER_DISTANCE && codeSeparatorPattern.matches(text.substring(gap))) {
            CandidateMatch(candidate, gap.count() * 2 + if (beforeMarker) 1 else 0)
        } else {
            null
        }
    }

    private data class Candidate(
        val code: String,
        val range: IntRange,
    )

    private data class CandidateMatch(
        val first: Candidate,
        val score: Int,
    )
}
