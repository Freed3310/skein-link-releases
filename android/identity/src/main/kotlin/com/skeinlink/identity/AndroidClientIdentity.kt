package com.skeinlink.identity

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.math.BigInteger
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.spec.ECGenParameterSpec
import java.util.Date
import javax.net.ssl.KeyManager
import javax.net.ssl.KeyManagerFactory
import javax.security.auth.x500.X500Principal

private const val ANDROID_KEY_STORE = "AndroidKeyStore"
private const val ALIAS = "skeinlink-client-identity"
private const val VALIDITY_MILLIS = 10L * 365 * 24 * 60 * 60 * 1000

object AndroidClientIdentity {
    fun getOrCreateEntry(): KeyStore.PrivateKeyEntry {
        val keyStore = KeyStore.getInstance(ANDROID_KEY_STORE).apply { load(null) }
        if (!keyStore.containsAlias(ALIAS)) {
            generate()
        }
        return keyStore.getEntry(ALIAS, null) as KeyStore.PrivateKeyEntry
    }

    fun keyManagers(): Array<KeyManager> {
        getOrCreateEntry()
        val keyStore = KeyStore.getInstance(ANDROID_KEY_STORE).apply { load(null) }
        return KeyManagerFactory
            .getInstance(KeyManagerFactory.getDefaultAlgorithm())
            .apply { init(keyStore, null) }
            .keyManagers
    }

    private fun generate() {
        val notBefore = Date()
        val notAfter = Date(notBefore.time + VALIDITY_MILLIS)
        val spec =
            KeyGenParameterSpec
                .Builder(ALIAS, KeyProperties.PURPOSE_SIGN)
                .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256)
                .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
                .setCertificateSubject(X500Principal("CN=$ALIAS"))
                .setCertificateSerialNumber(BigInteger.ONE)
                .setCertificateNotBefore(notBefore)
                .setCertificateNotAfter(notAfter)
                .build()
        KeyPairGenerator
            .getInstance(KeyProperties.KEY_ALGORITHM_EC, ANDROID_KEY_STORE)
            .apply { initialize(spec) }
            .generateKeyPair()
    }
}
