package com.skeinlink.identity

import com.skeinlink.core.pairing.sha256Fingerprint

interface LocalIdentityProvider {
    fun getCertificateFingerprint(): ByteArray
}

class AndroidKeystoreIdentityProvider : LocalIdentityProvider {
    override fun getCertificateFingerprint(): ByteArray =
        sha256Fingerprint(AndroidClientIdentity.getOrCreateEntry().certificate)
}
