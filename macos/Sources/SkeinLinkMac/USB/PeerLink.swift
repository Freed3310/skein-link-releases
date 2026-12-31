import Foundation

protocol PeerLink: AnyObject {
    func send(_ payload: Data) async throws
}

extension AsyncFramedConnection: PeerLink {}
