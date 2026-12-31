package com.skeinlink.features.files

import java.io.ByteArrayOutputStream

internal object MmsPdu {
    private const val FIELD_MESSAGE_TYPE = 0x8C
    private const val FIELD_TRANSACTION_ID = 0x98
    private const val FIELD_VERSION = 0x8D
    private const val FIELD_DATE = 0x85
    private const val FIELD_FROM = 0x89
    private const val FIELD_TO = 0x97
    private const val FIELD_MESSAGE_CLASS = 0x8A
    private const val FIELD_EXPIRY = 0x88
    private const val FIELD_PRIORITY = 0x8F
    private const val FIELD_MESSAGE_SIZE = 0x8E
    private const val FIELD_DELIVERY_REPORT = 0x86
    private const val FIELD_READ_REPORT = 0x90
    private const val FIELD_CONTENT_TYPE = 0x84

    private const val MESSAGE_TYPE_SEND_REQ = 0x80
    private const val MMS_VERSION_1_2 = 0x92
    private const val INSERT_ADDRESS_TOKEN = 0x81
    private const val NO = 0x81
    private const val MESSAGE_CLASS_PERSONAL = 0x80
    private const val PRIORITY_NORMAL = 0x81
    private const val DEFAULT_EXPIRY_SECONDS = 7 * 24 * 60 * 60L

    private const val MULTIPART_RELATED = 0xB3
    private const val PARAM_TYPE = 0x89
    private const val PARAM_START = 0x8A
    private const val PARAM_NAME = 0x85
    private const val PARAM_CHARSET = 0x81

    private const val SMIL_PART_CONTENT_ID = "<smil>"
    private const val SMIL_PART_NAME = "smil.xml"
    private const val TEXT_PART_CONTENT_ID = "<text>"
    private const val TEXT_PART_NAME = "text.txt"
    private const val HEADER_CONTENT_ID = 0xC0
    private const val HEADER_CONTENT_LOCATION = 0x8E

    fun sendRequest(
        transactionId: String,
        address: String,
        text: String,
        attachment: MmsAttachment?,
    ): ByteArray {
        val out = ByteArrayOutputStream()
        out.write(FIELD_MESSAGE_TYPE)
        out.write(MESSAGE_TYPE_SEND_REQ)
        out.write(FIELD_TRANSACTION_ID)
        WspWriter.writeTextString(out, transactionId)
        out.write(FIELD_VERSION)
        out.write(MMS_VERSION_1_2)
        out.write(FIELD_DATE)
        WspWriter.writeLongInteger(out, System.currentTimeMillis() / 1_000)
        out.write(FIELD_FROM)
        out.write(1)
        out.write(INSERT_ADDRESS_TOKEN)
        out.write(FIELD_TO)
        WspWriter.writeEncodedString(out, "$address/TYPE=PLMN")
        out.write(FIELD_MESSAGE_CLASS)
        out.write(MESSAGE_CLASS_PERSONAL)
        out.write(FIELD_EXPIRY)
        WspWriter.writeExpiry(out, DEFAULT_EXPIRY_SECONDS)
        out.write(FIELD_PRIORITY)
        out.write(PRIORITY_NORMAL)
        out.write(FIELD_MESSAGE_SIZE)
        WspWriter.writeLongInteger(
            out,
            text.toByteArray(Charsets.UTF_8).size.toLong() + (attachment?.bytes?.size ?: 0),
        )
        out.write(FIELD_DELIVERY_REPORT)
        out.write(NO)
        out.write(FIELD_READ_REPORT)
        out.write(NO)
        out.write(FIELD_CONTENT_TYPE)
        writeMultipartContentType(out)
        writeBody(out, text, attachment)
        return out.toByteArray()
    }

    private fun writeMultipartContentType(out: ByteArrayOutputStream) {
        val params = ByteArrayOutputStream()
        params.write(MULTIPART_RELATED)
        params.write(PARAM_START)
        WspWriter.writeTextString(params, SMIL_PART_CONTENT_ID)
        params.write(PARAM_TYPE)
        WspWriter.writeTextString(params, "application/smil")
        WspWriter.writeValueLength(out, params.size())
        params.writeTo(out)
    }

    private fun writeBody(
        out: ByteArrayOutputStream,
        text: String,
        attachment: MmsAttachment?,
    ) {
        val parts =
            buildList {
                add(smilPart(attachment))
                add(textPart(text))
                attachment?.let { add(filePart(it)) }
            }
        WspWriter.writeUintvar(out, parts.size)
        parts.forEach { part ->
            WspWriter.writeUintvar(out, part.headers.size)
            WspWriter.writeUintvar(out, part.data.size)
            out.write(part.headers)
            out.write(part.data)
        }
    }

    private fun smilPart(attachment: MmsAttachment?): Part {
        val media =
            attachment
                ?.let {
                    val element =
                        when {
                            it.mimeType.startsWith("image/") -> "img"
                            it.mimeType.startsWith("video/") -> "video"
                            it.mimeType.startsWith("audio/") -> "audio"
                            else -> "ref"
                        }
                    "<$element src=\"${xmlEscape(it.fileName)}\"/>"
                }.orEmpty()
        val body =
            "<smil><head><layout><root-layout/></layout></head>" +
                "<body><par dur=\"8000ms\"><text src=\"$TEXT_PART_NAME\"/>$media</par></body></smil>"
        return part(
            mimeType = "application/smil",
            name = SMIL_PART_NAME,
            contentId = SMIL_PART_CONTENT_ID,
            data = body.toByteArray(Charsets.UTF_8),
            includeCharset = false,
        )
    }

    private fun textPart(text: String): Part =
        part(
            mimeType = "text/plain",
            name = TEXT_PART_NAME,
            contentId = TEXT_PART_CONTENT_ID,
            data = text.toByteArray(Charsets.UTF_8),
            includeCharset = true,
        )

    private fun filePart(attachment: MmsAttachment): Part =
        part(
            mimeType = attachment.mimeType,
            name = attachment.fileName,
            contentId = "<${attachment.fileName}>",
            data = attachment.bytes,
            includeCharset = false,
        )

    private fun part(
        mimeType: String,
        name: String,
        contentId: String,
        data: ByteArray,
        includeCharset: Boolean,
    ): Part {
        val headers = ByteArrayOutputStream()
        val contentType = ByteArrayOutputStream()
        WspWriter.writeTextString(contentType, mimeType)
        contentType.write(PARAM_NAME)
        WspWriter.writeTextString(contentType, name)
        if (includeCharset) {
            contentType.write(PARAM_CHARSET)
            contentType.write(WspWriter.CHARSET_UTF8)
        }
        WspWriter.writeValueLength(headers, contentType.size())
        contentType.writeTo(headers)
        headers.write(HEADER_CONTENT_ID)
        WspWriter.writeQuotedString(headers, contentId)
        headers.write(HEADER_CONTENT_LOCATION)
        WspWriter.writeTextString(headers, name)
        return Part(headers.toByteArray(), data)
    }

    private data class Part(
        val headers: ByteArray,
        val data: ByteArray,
    )

    private fun xmlEscape(value: String): String =
        value
            .replace("&", "&amp;")
            .replace("\"", "&quot;")
            .replace("<", "&lt;")
            .replace(">", "&gt;")
}

private object WspWriter {
    const val CHARSET_UTF8 = 0xEA

    private const val RELATIVE_TIME = 0x81
    private const val LENGTH_QUOTE = 0x1F
    private const val SHORT_LENGTH_MAX = 30
    private const val QUOTED_STRING_FLAG = 0x22

    fun writeTextString(
        out: ByteArrayOutputStream,
        value: String,
    ) {
        out.write(value.toByteArray(Charsets.UTF_8))
        out.write(0)
    }

    fun writeQuotedString(
        out: ByteArrayOutputStream,
        value: String,
    ) {
        out.write(QUOTED_STRING_FLAG)
        out.write(value.toByteArray(Charsets.UTF_8))
        out.write(0)
    }

    fun writeEncodedString(
        out: ByteArrayOutputStream,
        value: String,
    ) {
        val encoded = ByteArrayOutputStream()
        encoded.write(CHARSET_UTF8)
        writeTextString(encoded, value)
        writeValueLength(out, encoded.size())
        encoded.writeTo(out)
    }

    fun writeExpiry(
        out: ByteArrayOutputStream,
        seconds: Long,
    ) {
        val encoded = ByteArrayOutputStream()
        encoded.write(RELATIVE_TIME)
        writeLongInteger(encoded, seconds)
        writeValueLength(out, encoded.size())
        encoded.writeTo(out)
    }

    fun writeLongInteger(
        out: ByteArrayOutputStream,
        value: Long,
    ) {
        require(value >= 0) { "long integer is unsigned" }
        var length = 1
        while (length < Long.SIZE_BYTES && value ushr (length * 8) != 0L) length += 1
        out.write(length)
        for (shift in (length - 1) * 8 downTo 0 step 8) {
            out.write(((value ushr shift) and 0xFF).toInt())
        }
    }

    fun writeValueLength(
        out: ByteArrayOutputStream,
        length: Int,
    ) {
        if (length <= SHORT_LENGTH_MAX) {
            out.write(length)
        } else {
            out.write(LENGTH_QUOTE)
            writeUintvar(out, length)
        }
    }

    fun writeUintvar(
        out: ByteArrayOutputStream,
        value: Int,
    ) {
        require(value >= 0) { "uintvar is unsigned" }
        val septets = ArrayDeque<Int>()
        var rest = value
        do {
            septets.addFirst(rest and 0x7F)
            rest = rest ushr 7
        } while (rest > 0)
        septets.forEachIndexed { index, septet ->
            out.write(if (index == septets.size - 1) septet else septet or 0x80)
        }
    }
}

internal data class MmsAttachment(
    val fileName: String,
    val mimeType: String,
    val bytes: ByteArray,
) {
    override fun equals(other: Any?): Boolean =
        other is MmsAttachment &&
            fileName == other.fileName &&
            mimeType == other.mimeType &&
            bytes.contentEquals(other.bytes)

    override fun hashCode(): Int = (fileName.hashCode() * 31 + mimeType.hashCode()) * 31 + bytes.contentHashCode()
}
