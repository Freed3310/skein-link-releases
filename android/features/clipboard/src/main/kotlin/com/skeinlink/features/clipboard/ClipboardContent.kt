package com.skeinlink.features.clipboard

const val MAX_CLIPBOARD_IMAGE_BYTES = 5 * 1024 * 1024

sealed interface ClipboardContent {
    data class Text(
        val value: String,
    ) : ClipboardContent

    class Image(
        data: ByteArray,
        val mimeType: String,
    ) : ClipboardContent {
        val data = data.copyOf()

        override fun equals(other: Any?): Boolean =
            other is Image && mimeType == other.mimeType && data.contentEquals(other.data)

        override fun hashCode(): Int = 31 * mimeType.hashCode() + data.contentHashCode()

        override fun toString(): String = "Image(mimeType=$mimeType, bytes=${data.size})"
    }
}

internal fun ClipboardContent.isEmpty(): Boolean =
    when (this) {
        is ClipboardContent.Text -> value.isBlank()
        is ClipboardContent.Image ->
            data.isEmpty() ||
                data.size > MAX_CLIPBOARD_IMAGE_BYTES ||
                !mimeType.isImageMimeType()
    }

internal fun String.isImageMimeType(): Boolean = startsWith("image/", ignoreCase = true)
