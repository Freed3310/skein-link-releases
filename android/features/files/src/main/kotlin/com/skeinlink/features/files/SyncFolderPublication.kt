package com.skeinlink.features.files

import android.content.Context
import android.net.Uri
import android.provider.DocumentsContract
import android.util.AtomicFile
import org.json.JSONObject
import java.io.File
import java.io.FileNotFoundException
import java.io.FileOutputStream
import java.util.UUID

internal class SyncFolderPublication(
    context: Context,
    tree: Uri,
    private val find: (Uri, String) -> Uri?,
) {
    private val resolver = context.contentResolver
    private val directory =
        context.filesDir.resolve("sync-folder-recovery/${tree.toString().byteInputStream().use(::sha256Hex)}")
    private val original = directory.resolve("original.bin")
    private val journal = AtomicFile(directory.resolve("pending.json"))

    fun publish(
        temporary: Uri,
        temporaryName: String,
        parent: Uri,
        name: String,
        existing: Uri?,
        previousHash: String?,
        expectedHash: String,
    ) {
        if (existing == null) {
            checkNotNull(DocumentsContract.renameDocument(resolver, temporary, name)) {
                "Could not publish synchronized file"
            }
            return
        }
        checkNotNull(previousHash) { "Could not read original synchronized file" }
        saveOriginal(existing, previousHash)
        val pending =
            Pending(parent, name, temporaryName, ".skein-${UUID.randomUUID()}.restore", previousHash, expectedHash)
        save(pending)
        try {
            check(hash(existing) == previousHash) { "Original synchronized file changed before publication" }
            check(DocumentsContract.deleteDocument(resolver, existing)) { "Could not replace synchronized file" }
            checkNotNull(DocumentsContract.renameDocument(resolver, temporary, name)) {
                "Could not publish synchronized file"
            }
            recover()
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            try {
                recover()
            } catch (
                @Suppress("TooGenericExceptionCaught") recoveryError: Exception,
            ) {
                error.addSuppressed(recoveryError)
            }
            throw error
        }
    }

    fun recover() {
        val pending = load() ?: return
        val target = find(pending.parent, pending.name)
        if (target != null) {
            val digest = hash(target)
            check(digest == pending.previousHash || digest == pending.expectedHash) {
                "Synchronized file changed during recovery; original retained in private recovery storage"
            }
        } else {
            check(original.inputStream().use(::sha256Hex) == pending.previousHash) {
                "Invalid synchronized recovery copy"
            }
            val restored = find(pending.parent, pending.restoreName)
            val temporary =
                if (restored != null && hash(restored) == pending.previousHash) {
                    restored
                } else {
                    if (restored != null) check(DocumentsContract.deleteDocument(resolver, restored))
                    createRestore(pending)
                }
            checkNotNull(DocumentsContract.renameDocument(resolver, temporary, pending.name)) {
                "Could not restore synchronized file; original retained in private recovery storage"
            }
            check(find(pending.parent, pending.name)?.let(::hash) == pending.previousHash) {
                "Could not verify restored synchronized file"
            }
        }
        for (name in listOf(pending.temporaryName, pending.restoreName)) {
            find(pending.parent, name)?.let { check(DocumentsContract.deleteDocument(resolver, it)) }
        }
        journal.delete()
        original.delete()
    }

    private fun saveOriginal(
        existing: Uri,
        expectedHash: String,
    ) {
        check(directory.isDirectory || directory.mkdirs()) { "Could not create synchronized recovery storage" }
        val temporary = directory.resolve("original.tmp")
        try {
            FileOutputStream(temporary).use { output ->
                requireNotNull(resolver.openInputStream(existing)).use { it.copyTo(output) }
                output.fd.sync()
            }
            check(temporary.inputStream().use(::sha256Hex) == expectedHash) {
                "Original synchronized file changed"
            }
            check(temporary.renameTo(original)) { "Could not retain original synchronized file" }
        } finally {
            temporary.delete()
        }
    }

    private fun createRestore(pending: Pending): Uri {
        val temporary =
            checkNotNull(
                DocumentsContract.createDocument(
                    resolver,
                    pending.parent,
                    "application/octet-stream",
                    pending.restoreName,
                ),
            ) { "Could not create synchronized recovery file" }
        requireNotNull(resolver.openOutputStream(temporary, "wt")).use { output ->
            original.inputStream().use { it.copyTo(output) }
        }
        check(hash(temporary) == pending.previousHash) { "Could not verify synchronized recovery file" }
        return temporary
    }

    private fun hash(uri: Uri): String = requireNotNull(resolver.openInputStream(uri)).use(::sha256Hex)

    private fun save(pending: Pending) {
        val data =
            JSONObject()
                .put("parent", pending.parent.toString())
                .put("name", pending.name)
                .put("temporaryName", pending.temporaryName)
                .put("restoreName", pending.restoreName)
                .put("previousHash", pending.previousHash)
                .put("expectedHash", pending.expectedHash)
                .toString()
                .toByteArray(Charsets.UTF_8)
        val output = journal.startWrite()
        try {
            output.write(data)
            journal.finishWrite(output)
            check(journal.readFully().contentEquals(data)) { "Could not commit synchronized recovery journal" }
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            journal.failWrite(output)
            throw error
        }
    }

    private fun load(): Pending? {
        val input =
            try {
                journal.openRead()
            } catch (error: FileNotFoundException) {
                if (journal.baseFile.exists() || File(journal.baseFile.path + ".bak").exists()) throw error
                return null
            }
        val data = input.use { JSONObject(it.readBytes().toString(Charsets.UTF_8)) }
        return Pending(
            Uri.parse(data.getString("parent")),
            data.getString("name"),
            data.getString("temporaryName"),
            data.getString("restoreName"),
            data.getString("previousHash"),
            data.getString("expectedHash"),
        )
    }

    private data class Pending(
        val parent: Uri,
        val name: String,
        val temporaryName: String,
        val restoreName: String,
        val previousHash: String,
        val expectedHash: String,
    )
}
