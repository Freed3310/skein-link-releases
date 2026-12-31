import Network

enum LanTCPPolicy {
    static func makeOptions() -> NWProtocolTCP.Options {
        let options = NWProtocolTCP.Options()
        options.noDelay = true
        options.enableKeepalive = true
        options.keepaliveIdle = 60
        options.keepaliveInterval = 10
        options.keepaliveCount = 6
        return options
    }
}
