import AppKit
import UniformTypeIdentifiers

final class ShareViewController: NSViewController {
    private var started = false

    override func loadView() {
        let label = NSTextField(labelWithString: String(localized: "Sending with Skein Link…"))
        label.alignment = .center
        label.font = .systemFont(ofSize: 13, weight: .medium)
        let container = NSView(frame: NSRect(x: 0, y: 0, width: 300, height: 86))
        label.translatesAutoresizingMaskIntoConstraints = false
        container.addSubview(label)
        NSLayoutConstraint.activate([
            label.centerXAnchor.constraint(equalTo: container.centerXAnchor),
            label.centerYAnchor.constraint(equalTo: container.centerYAnchor),
        ])
        view = container
    }

    override func viewDidAppear() {
        super.viewDidAppear()
        guard !started else { return }
        started = true
        loadSharedURLs { [weak self] urls in
            self?.openInSkeinLink(urls)
        }
    }

    private func loadSharedURLs(completion: @escaping ([URL]) -> Void) {
        let providers = (extensionContext?.inputItems as? [NSExtensionItem] ?? [])
            .compactMap(\.attachments)
            .flatMap { $0 }
            .filter {
                $0.hasItemConformingToTypeIdentifier(UTType.fileURL.identifier) ||
                $0.hasItemConformingToTypeIdentifier(UTType.url.identifier)
            }
        guard !providers.isEmpty else { return completion([]) }

        let group = DispatchGroup()
        let lock = NSLock()
        var urls: [URL] = []
        for provider in providers {
            group.enter()
            let type = provider.hasItemConformingToTypeIdentifier(UTType.url.identifier)
                ? UTType.url.identifier : UTType.fileURL.identifier
            provider.loadItem(forTypeIdentifier: type, options: nil) { item, _ in
                let url: URL?
                if let item = item as? URL {
                    url = item
                } else if let text = item as? String {
                    url = URL(string: text)
                } else if let data = item as? Data {
                    url = URL(dataRepresentation: data, relativeTo: nil)
                } else {
                    url = nil
                }
                if let url {
                    lock.lock()
                    urls.append(url)
                    lock.unlock()
                }
                group.leave()
            }
        }
        group.notify(queue: .main) {
            let webLinks = urls.filter { ["http", "https"].contains($0.scheme?.lowercased() ?? "") }
            completion(webLinks.isEmpty ? urls.filter(\.isFileURL) : webLinks)
        }
    }

    private func openInSkeinLink(_ urls: [URL]) {
        guard !urls.isEmpty,
              let appURL = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.skeinlink.mac") else {
            extensionContext?.cancelRequest(withError: ShareExtensionError.unavailable)
            return
        }
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.activates = true
        NSWorkspace.shared.open(
            urls,
            withApplicationAt: appURL,
            configuration: configuration
        ) { [weak self] _, error in
            DispatchQueue.main.async {
                if let error {
                    self?.extensionContext?.cancelRequest(withError: error)
                } else {
                    self?.extensionContext?.completeRequest(returningItems: nil)
                }
            }
        }
    }
}

private enum ShareExtensionError: LocalizedError {
    case unavailable

    var errorDescription: String? {
        String(localized: "Skein Link is unavailable")
    }
}
