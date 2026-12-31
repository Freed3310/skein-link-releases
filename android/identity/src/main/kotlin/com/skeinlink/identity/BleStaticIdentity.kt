package com.skeinlink.identity

import android.content.Context
import android.content.SharedPreferences
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import com.skeinlink.core.crypto.BleX25519
import com.skeinlink.core.crypto.BleX25519KeyPair
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

private const val ANDROID_KEY_STORE = "AndroidKeyStore"
private const val WRAPPING_KEY_ALIAS = "skeinlink-ble-identity-wrapper"
private const val PREFS_NAME = "skeinlink_ble_identity"
private const val PRIVATE_KEY_PREF = "private_key_pkcs8_wrapped_b64"
private const val IV_PREF = "wrap_iv_b64"
private const val PUBLIC_KEY_PREF = "public_key_raw_b64"
private const val GCM_TAG_BITS = 128

object BleStaticIdentity {
    fun getOrCreate(context: Context): BleX25519KeyPair {
        val prefs = context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        load(prefs)?.let { return it }

        val generated = BleX25519.generateKeyPair()
        store(prefs, generated)
        return generated
    }

    private fun load(prefs: SharedPreferences): BleX25519KeyPair? {
        val wrappedB64 = prefs.getString(PRIVATE_KEY_PREF, null)
        val ivB64 = prefs.getString(IV_PREF, null)
        val publicB64 = prefs.getString(PUBLIC_KEY_PREF, null)
        if (wrappedB64 == null || ivB64 == null || publicB64 == null) return null

        val pkcs8 = unwrap(Base64.decode(wrappedB64, Base64.NO_WRAP), Base64.decode(ivB64, Base64.NO_WRAP))
        val privateKey = BleX25519.privateKeyFromRawPkcs8(pkcs8)
        return BleX25519KeyPair(publicKeyRaw = Base64.decode(publicB64, Base64.NO_WRAP), privateKey = privateKey)
    }

    private fun store(
        prefs: SharedPreferences,
        keyPair: BleX25519KeyPair,
    ) {
        val pkcs8 =
            keyPair.privateKey.encoded
                ?: error("X25519 private key must expose a PKCS8 encoding to be persisted")
        val (wrapped, iv) = wrap(pkcs8)
        prefs
            .edit()
            .putString(PRIVATE_KEY_PREF, Base64.encodeToString(wrapped, Base64.NO_WRAP))
            .putString(IV_PREF, Base64.encodeToString(iv, Base64.NO_WRAP))
            .putString(PUBLIC_KEY_PREF, Base64.encodeToString(keyPair.publicKeyRaw, Base64.NO_WRAP))
            .apply()
    }

    private fun wrap(plaintext: ByteArray): Pair<ByteArray, ByteArray> {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, getOrCreateWrappingKey())
        return cipher.doFinal(plaintext) to cipher.iv
    }

    private fun unwrap(
        ciphertext: ByteArray,
        iv: ByteArray,
    ): ByteArray {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, getOrCreateWrappingKey(), GCMParameterSpec(GCM_TAG_BITS, iv))
        return cipher.doFinal(ciphertext)
    }

    private fun getOrCreateWrappingKey(): SecretKey {
        val keyStore = KeyStore.getInstance(ANDROID_KEY_STORE).apply { load(null) }
        (keyStore.getKey(WRAPPING_KEY_ALIAS, null) as? SecretKey)?.let { return it }

        val spec =
            KeyGenParameterSpec
                .Builder(WRAPPING_KEY_ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build()
        return KeyGenerator
            .getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEY_STORE)
            .apply { init(spec) }
            .generateKey()
    }
}
