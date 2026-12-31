package com.skeinlink.cloudrelay

private const val DEFAULT_PORT = 58_000

fun main(args: Array<String>) {
    val port = args.firstOrNull()?.toIntOrNull() ?: DEFAULT_PORT
    val server =
        RelayServer(
            RelayTls.createServerSocket(port, RelayTlsConfiguration.fromEnvironment()),
            RelayLimits.fromEnvironment(),
        )
    Runtime.getRuntime().addShutdownHook(Thread(server::close))
    println("Skein Link relay listening with TLS 1.3 on 0.0.0.0:${server.port}")
    server.serveForever()
}
