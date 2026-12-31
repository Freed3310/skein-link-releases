package com.skeinlink.features.notifications

import java.util.Locale

internal enum class MusicReactionKind { LIKE, DISLIKE }

internal fun musicReactionKind(
    actionId: String,
    label: String,
): MusicReactionKind? {
    val name = label.lowercase(Locale.ROOT)
    val identifier = actionId.lowercase(Locale.ROOT)
    return when {
        name.isDislikeAction() -> MusicReactionKind.DISLIKE
        name.isLikeAction() -> MusicReactionKind.LIKE
        identifier.isDislikeAction() -> MusicReactionKind.DISLIKE
        identifier.isLikeAction() -> MusicReactionKind.LIKE
        else -> null
    }
}

internal fun musicReactionSelected(label: String): Boolean {
    val name = label.lowercase(Locale.ROOT)
    return ("выбрано" in name && "не выбрано" !in name) ||
        ("selected" in name && "not selected" !in name && "unselected" !in name)
}

private fun String.isDislikeAction(): Boolean =
    listOf("dislike", "thumb_down", "thumbs_down", "thumb down", "thumbs down", "не нравится", "дизлайк")
        .any(::contains)

private fun String.isLikeAction(): Boolean =
    listOf("like", "thumb_up", "thumbs_up", "thumb up", "thumbs up", "нравится", "лайк", "favorite")
        .any(::contains)
