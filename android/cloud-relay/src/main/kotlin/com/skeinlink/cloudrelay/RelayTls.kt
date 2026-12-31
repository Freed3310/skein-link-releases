package com.skeinlink.cloudrelay

import java.net.InetAddress
import java.nio.file.Files
import java.nio.file.Path
import java.security.KeyStore
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLServerSocket

internal data class RelayTlsConfiguration(
    val keyStorePath: Path,
    val passwordFilePath: Path,
) {
    companion object {
        private const val KEYSTORE_ENV = "SKEINLINK_RELAY_TLS_KEYSTORE"
        private const val PASSWORD_FILE_ENV = "SKEINLINK_RELAY_TLS_PASSWORD_FILE"

        fun fromEnvironment(environment: Map<String, String> = System.getenv()): RelayTlsConfiguration {
            val keyStore =
                environment[KEYSTORE_ENV]?.takeIf(String::isNotBlank)
                    ?: error("$KEYSTORE_ENV must point to the relay PKCS#12 keystore")
            val passwordFile =
                environment[PASSWORD_FILE_ENV]?.takeIf(String::isNotBlank)
                    ?: error("$PASSWORD_FILE_ENV must point to the keystore password file")
            return RelayTlsConfiguration(Path.of(keyStore), Path.of(passwordFile))
        }
    }
}

internal object RelayTls {
    const val PROTOCOL = "TLSv1.3"

    fun createServerSocket(
        port: Int,
        configuration: RelayTlsConfiguration,
        bindAddress: InetAddress = InetAddress.getByName("0.0.0.0"),
    ): SSLServerSocket {
        val password = Files.readString(configuration.passwordFilePath).trim().toCharArray()
        require(password.isNotEmpty()) { "Relay TLS keystore password is empty" }
        val keyStore =
            KeyStore.getInstance("PKCS12").apply {
                Files.newInputStream(configuration.keyStorePath).use { load(it, password) }
            }
        val keyManagers =
            KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply {
                init(keyStore, password)
            }
        val context =
            SSLContext.getInstance(PROTOCOL).apply {
                init(keyManagers.keyManagers, null, null)
            }
        return (context.serverSocketFactory.createServerSocket(port, BACKLOG, bindAddress) as SSLServerSocket)
            .apply {
                enabledProtocols = arrayOf(PROTOCOL)
                needClientAuth = false
            }
    }

    private const val BACKLOG = 50
}
