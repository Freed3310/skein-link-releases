import AppKit
import QuickLookThumbnailing
import SwiftUI
import UniformTypeIdentifiers

struct NestedScreenHeader: View {
    let title: LocalizedStringKey
    var onBack: () -> Void

    var body: some View {
        HStack(spacing: 8) {
            Button(action: onBack) {
                Image(systemName: "chevron.left")
                    .font(.system(size: 14, weight: .semibold))
                    .frame(width: 32, height: 32)
                    .contentShape(Rectangle())
            }
            .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 16))
            .help("Back")
            Text(title)
                .font(.system(size: 22, weight: .semibold))
            Spacer()
        }
        .skeinLinkHeadingInset()
    }
}

struct SendFileView: View {
    @Environment(\.floatingNavigationInset) private var navigationInset
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject private var store: FileTransferStore
    var presentation: ContentPresentation
    var onBack: () -> Void
    var historyOnly: Bool
    var onBrowsePhone: (() -> Void)?
    var onCompose: (() -> Void)?
    var onPreview: ((FileTransferItem) -> Void)?
    var panelFocus: FocusState<HomePanel?>.Binding?

    @State private var showingImporter = false
    @State private var dropTargeted = false

    init(
        server: SkeinLinkServer,
        presentation: ContentPresentation,
        onBack: @escaping () -> Void,
        historyOnly: Bool = false,
        onBrowsePhone: (() -> Void)? = nil,
        onCompose: (() -> Void)? = nil,
        onPreview: ((FileTransferItem) -> Void)? = nil,
        panelFocus: FocusState<HomePanel?>.Binding? = nil
    ) {
        self.server = server
        _store = ObservedObject(wrappedValue: server.fileTransferStore)
        self.presentation = presentation
        self.onBack = onBack
        self.historyOnly = historyOnly
        self.onBrowsePhone = onBrowsePhone
        self.onCompose = onCompose
        self.onPreview = onPreview
        self.panelFocus = panelFocus
    }

    var body: some View {
        ScrollView {
            if historyOnly {
                FileHistoryOverview(items: store.items, queuedBytes: store.queuedBytes,
                                    deviceName: server.androidDeviceName, isPaired: server.isPaired,
                                    onBrowsePhone: onBrowsePhone, onCompose: onCompose,
                                    onPreview: { item in
                                        if let onPreview { onPreview(item) }
                                        else { FileHistoryLocalActions.reveal(item) }
                                    },
                                    onPause: server.pauseFileTransfer,
                                    onResume: server.resumeFileTransfer,
                                    onCancel: server.cancelFileTransfer,
                                    onClear: server.clearFileTransferHistory,
                                    panelFocus: panelFocus)
                    .padding(EdgeInsets(top: 8, leading: presentation == .popover ? 18 : 22,
                                        bottom: max(16, navigationInset), trailing: presentation == .popover ? 18 : 22))
            } else {
                VStack(alignment: .leading, spacing: 18) {
                    header
                    connectionStatus
                    dropZone
                    if store.queuedBytes > 0 {
                        Text(String(format: NSLocalizedString("Local copies in queue: %@", comment: ""),
                                    ByteCountFormatter.string(fromByteCount: store.queuedBytes, countStyle: .file)))
                            .font(.system(size: 12)).foregroundStyle(.secondary)
                    }
                    recentCard
                }
                .padding(EdgeInsets(top: 20, leading: presentation == .popover ? 18 : 22,
                                    bottom: max(16, navigationInset), trailing: presentation == .popover ? 18 : 22))
                .frame(maxWidth: presentation == .window ? 600 : .infinity)
                .frame(maxWidth: .infinity)
            }
        }
        .fileImporter(
            isPresented: $showingImporter,
            allowedContentTypes: [.item],
            allowsMultipleSelection: true
        ) { result in
            if case let .success(urls) = result { server.sendFiles(urls) }
        }
    }

    private var header: some View {
        NestedScreenHeader(title: "Send File", onBack: onBack)
    }

    private var connectionStatus: some View {
        HStack(spacing: 8) {
            Circle()
                .fill(server.hasActiveLanConnection ? Color.green : Color.secondary)
                .frame(width: 7, height: 7)
            Text(
                server.hasActiveLanConnection
                    ? String(
                        format: NSLocalizedString("Sending to %@ · %@", comment: ""),
                        server.androidDeviceName,
                        server.activeTransportId.map {
                            [TransportPriority.lan, TransportPriority.cloud].contains($0)
                        } == true
                            ? "INTERNET"
                            : (server.activeTransportId ?? "").uppercased()
                    )
                    : NSLocalizedString("Choose files now – they will be sent when connected", comment: "")
            )
            .font(.system(size: 13))
            .foregroundStyle(.secondary)
        }
    }

    private var dropZone: some View {
        VStack(spacing: 14) {
            Image(systemName: "doc.badge.arrow.up")
                .font(.system(size: 30, weight: .light))
                .foregroundStyle(.secondary)
            VStack(spacing: 4) {
                Text("Drag files here to send")
                    .font(.system(size: 15))
                    .foregroundStyle(.secondary)
                Text("or drag a file directly onto the app icon in the menu bar")
                    .font(.system(size: 10))
                    .foregroundStyle(.tertiary)
                    .lineLimit(2)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: presentation == .popover ? 250 : 420)
                    .padding(.horizontal, 12)
            }
            .multilineTextAlignment(.center)
            Button {
                showingImporter = true
            } label: {
                Text("Choose File…")
                    .font(.system(size: 13, weight: .semibold))
                    .padding(.horizontal, 18)
                    .frame(minHeight: 36)
                    .contentShape(Capsule())
                    .background(SkeinLinkPalette.onSurface.opacity(0.13), in: Capsule())
            }
            .buttonStyle(SkeinLinkTileButtonStyle())
            .disabled(!server.isPaired)
        }
        .padding(.vertical, presentation == .popover ? 22 : 10)
        .frame(maxWidth: .infinity, minHeight: presentation == .window ? 150 : 168)
        .background(SkeinLinkPalette.onSurface.opacity(dropTargeted ? 0.12 : 0.045), in: RoundedRectangle(cornerRadius: 22))
        .overlay {
            RoundedRectangle(cornerRadius: 22, style: .continuous)
                .stroke(
                    SkeinLinkPalette.onSurface.opacity(dropTargeted ? 0.45 : 0.22),
                    style: StrokeStyle(lineWidth: 1.2, dash: [5, 4])
                )
        }
        .onDrop(of: [UTType.fileURL.identifier], isTargeted: $dropTargeted) { providers in
            guard server.isPaired else { return false }
            loadDroppedFiles(providers)
            return true
        }
    }

    private var recentCard: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Recent")
                .font(.system(size: 17, weight: .semibold))
                .padding(.horizontal, 16)
            if store.items.isEmpty {
                SkeinLinkEmptyState(
                    symbol: "tray",
                    title: "No transfers yet",
                    detail: "Files you send or receive appear here"
                )
                .frame(minHeight: 120)
                .padding(.horizontal, 16)
            } else {
                VStack(spacing: 0) {
                    ForEach(Array(store.items.enumerated()), id: \.element.id) { index, item in
                        TransferRow(
                            item: item,
                            onPause: { server.pauseFileTransfer(item.id) },
                            onResume: { server.resumeFileTransfer(item.id) },
                            onCancel: { server.cancelFileTransfer(item.id) }
                        )
                        if index != store.items.indices.last {
                            Divider().opacity(0.3)
                        }
                    }
                }
            }
        }
        .padding(.vertical, 16)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(SkeinLinkPalette.onSurface.opacity(0.055), in: RoundedRectangle(cornerRadius: 22))
        .overlay {
            RoundedRectangle(cornerRadius: 22, style: .continuous)
                .stroke(SkeinLinkPalette.onSurface.opacity(0.14), lineWidth: 1)
        }
    }

    private func loadDroppedFiles(_ providers: [NSItemProvider]) {
        for provider in providers where provider.hasItemConformingToTypeIdentifier(UTType.fileURL.identifier) {
            provider.loadItem(forTypeIdentifier: UTType.fileURL.identifier, options: nil) { item, _ in
                let url: URL?
                if let data = item as? Data {
                    url = URL(dataRepresentation: data, relativeTo: nil)
                } else {
                    url = item as? URL
                }
                guard let url else { return }
                Task { @MainActor in server.sendFiles([url]) }
            }
        }
    }
}

struct TransferRow: View {
    let item: FileTransferItem
    let onPause: () -> Void
    let onResume: () -> Void
    let onCancel: () -> Void

    var body: some View {
        HStack(spacing: 12) {
                TransferFilePreview(item: item)
                VStack(alignment: .leading, spacing: 4) {
                    Button(action: revealInFinder) {
                        Text(item.fileName)
                            .font(.system(size: 13.5, weight: .medium))
                            .lineLimit(1)
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 6, fillsWidth: true))
                    if item.state == .inProgress || item.state == .queued || item.state == .paused {
                        ProgressView(value: item.progress)
                            .progressViewStyle(.linear)
                    } else {
                        Text(description)
                            .font(.system(size: 11.5))
                            .foregroundStyle(item.state == .failed ? Color.red : Color.secondary)
                            .lineLimit(1)
                    }
                }
                Spacer(minLength: 8)
                switch item.state {
                case .preparing:
                    Button(action: onCancel) { Image(systemName: "xmark.circle") }
                        .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 8, roominess: EdgeInsets(top: 4, leading: 6, bottom: 4, trailing: 6)))
                case .waiting:
                    Button(action: onPause) { Image(systemName: "pause.fill") }
                        .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 8, roominess: EdgeInsets(top: 4, leading: 6, bottom: 4, trailing: 6)))
                    Button(action: onCancel) { Image(systemName: "xmark.circle") }
                        .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 8, roominess: EdgeInsets(top: 4, leading: 6, bottom: 4, trailing: 6)))
                case .inProgress, .queued, .paused:
                    Button(action: item.state == .paused ? onResume : onPause) {
                        Image(systemName: item.state == .paused ? "play.fill" : "pause.fill")
                    }
                    .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 8, roominess: EdgeInsets(top: 4, leading: 6, bottom: 4, trailing: 6)))
                    Button(action: onCancel) {
                        Image(systemName: "xmark.circle")
                    }
                    .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 8, roominess: EdgeInsets(top: 4, leading: 6, bottom: 4, trailing: 6)))
                case .completed:
                    Image(systemName: "checkmark")
                        .font(.system(size: 14, weight: .semibold))
                        .symbolRenderingMode(.monochrome)
                        .foregroundStyle(.green)
                        .frame(width: 18, height: 18)
                        .fixedSize()
                case .failed:
                    if item.retainedBytes != nil {
                        Button(action: onResume) { Image(systemName: "play.fill") }
                            .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 8, roominess: EdgeInsets(top: 4, leading: 6, bottom: 4, trailing: 6)))
                        Button(action: onCancel) { Image(systemName: "xmark.circle") }
                            .buttonStyle(SkeinLinkRowButtonStyle(cornerRadius: 8, roominess: EdgeInsets(top: 4, leading: 6, bottom: 4, trailing: 6)))
                    } else {
                        Image(systemName: "xmark")
                            .foregroundStyle(.red)
                            .frame(width: 18, height: 18)
                    }
                case .cancelled:
                    Image(systemName: "xmark")
                        .foregroundStyle(.secondary)
                        .frame(width: 18, height: 18)
                }
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 10)
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
    }

    private func revealInFinder() {
        guard let path = item.localPath else { return }
        let url = URL(fileURLWithPath: path)
        if FileManager.default.fileExists(atPath: path) {
            NSWorkspace.shared.activateFileViewerSelecting([url])
        } else {
            NSWorkspace.shared.open(url.deletingLastPathComponent())
        }
    }

    private var description: String {
        if item.state == .preparing { return String(localized: "Saving a local copy…") }
        if item.state == .waiting { return String(localized: "Waiting for connection") }
        if item.state == .failed { return String(localized: "Transfer failed") }
        if item.state == .cancelled { return String(localized: "Transfer cancelled") }
        let size = ByteCountFormatter.string(fromByteCount: item.sizeBytes, countStyle: .file)
        let formatKey = item.direction == .sent ? "Sent to %@ · %@" : "Received from %@ · %@"
        return String(format: NSLocalizedString(formatKey, comment: ""), item.peerName, size)
    }
}

struct FileHistoryOverview: View {
    let items: [FileTransferItem]
    let queuedBytes: Int64
    let deviceName: String
    let isPaired: Bool
    var onBrowsePhone: (() -> Void)?
    var onCompose: (() -> Void)?
    let onPreview: (FileTransferItem) -> Void
    let onPause: (String) -> Void
    let onResume: (String) -> Void
    let onCancel: (String) -> Void
    let onClear: () -> Void
    var panelFocus: FocusState<HomePanel?>.Binding?
    @Environment(\.locale) private var locale
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            RedesignPageHeader(title: "Files") {
                if let onCompose {
                    Button(action: onCompose) {
                        Image(systemName: "square.and.arrow.up").font(.system(size: 19)).frame(width: 38, height: 38)
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 11))
                    .modifier(FilePanelFocus(binding: panelFocus, panel: .sendFile))
                    .accessibilityLabel(Text("Send File"))
                    .disabled(!isPaired)
                }
            }
            HStack(alignment: .center, spacing: 8) {
                Text("Android files and transfer history").font(.system(size: 11))
                    .lineSpacing(4).fixedSize(horizontal: false, vertical: true)
                    .skeinLinkHeadingInset()
                Spacer(minLength: 0)
                Button(action: onClear) {
                    Text("Clear").font(.system(size: 11)).padding(.horizontal, 9).frame(minHeight: 32)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 8, hoverOpacity: 0.105))
                .disabled(!items.contains { !$0.state.isUnfinished })
                .accessibilityIdentifier("files-clear")
            }
            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
            .padding(.bottom, 18)
            RedesignList {
                if let onBrowsePhone {
                    RedesignRow(symbol: "folder", title: "Files on Android",
                                detail: String(format: localized("Browse folders on %@"), deviceName),
                                iconColumnWidth: 44, contentSpacing: 11, action: onBrowsePhone)
                        .modifier(FilePanelFocus(binding: panelFocus, panel: .phoneFiles))
                    if !items.isEmpty { Divider().opacity(0.2) }
                }
                ForEach(Array(items.enumerated()), id: \.element.id) { index, item in
                    FileHistoryRow(item: item, onOpen: { onPreview(item) },
                                   onPause: { onPause(item.id) }, onResume: { onResume(item.id) },
                                   onCancel: { onCancel(item.id) }, panelFocus: panelFocus)
                    if index != items.indices.last { Divider().opacity(0.2) }
                }
            }
            if items.isEmpty {
                SkeinLinkEmptyState(symbol: "tray", title: "No transfers yet", detail: "Files you send or receive appear here")
                    .frame(maxWidth: .infinity, minHeight: 150).padding(.top, 16)
            }
            if queuedBytes > 0 {
                Text(String(format: localized("Local copies in queue: %@"),
                            ByteCountFormatter.string(fromByteCount: queuedBytes, countStyle: .file)))
                    .font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .padding(.top, 16)
            }
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: items.map(\.id))
        .animation(reduceMotion ? nil : RedesignMotion.page, value: items.map(\.state))
    }

    private func localized(_ key: String) -> String {
        String(localized: String.LocalizationValue(key), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }
}

private struct FilePanelFocus: ViewModifier {
    let binding: FocusState<HomePanel?>.Binding?
    let panel: HomePanel
    @ViewBuilder func body(content: Content) -> some View {
        if let binding { content.focused(binding, equals: panel) }
        else { content }
    }
}

struct FileHistoryRow: View {
    let item: FileTransferItem
    let onOpen: () -> Void
    let onPause: () -> Void
    let onResume: () -> Void
    let onCancel: () -> Void
    var panelFocus: FocusState<HomePanel?>.Binding?
    @Environment(\.locale) private var locale

    var body: some View {
        HStack(spacing: 0) {
            Button(action: onOpen) {
                HStack(spacing: 11) {
                    TransferFilePreview(item: item)
                    VStack(alignment: .leading, spacing: 4) {
                        Text(item.fileName).font(.system(size: 12, weight: .semibold))
                            .lineLimit(1).truncationMode(.middle)
                        Text(FileHistoryPresentation.status(item, locale: locale)).font(.system(size: 10))
                            .foregroundStyle(item.state == .failed ? SkeinLinkPalette.dangerInk : SkeinLinkPalette.onSurface.opacity(0.74))
                            .fixedSize(horizontal: false, vertical: true)
                        if [.inProgress, .queued, .paused].contains(item.state) {
                            HomeTaskProgress(waiting: false, value: item.progress)
                                .accessibilityLabel(Text("File transfer"))
                        }
                    }.frame(maxWidth: .infinity, alignment: .leading)
                    Image(systemName: "chevron.right").font(.system(size: 11))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.45))
                }.padding(13).frame(maxWidth: .infinity, minHeight: 58, alignment: .leading)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 0))
            .modifier(FilePanelFocus(binding: panelFocus, panel: .transfer(item.id)))
            FileHistoryControls(item: item, onPause: onPause, onResume: onResume, onCancel: onCancel)
                .padding(.trailing, item.state.isUnfinished || (item.state == .failed && item.retainedBytes != nil) ? 10 : 0)
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
    }
}

struct FileHistoryControls: View {
    let item: FileTransferItem
    let onPause: () -> Void
    let onResume: () -> Void
    let onCancel: () -> Void

    var body: some View {
        HStack(spacing: 4) {
            if [.waiting, .inProgress, .queued, .paused].contains(item.state) || (item.state == .failed && item.retainedBytes != nil) {
                let resumes = item.state == .paused || item.state == .failed
                Button(action: resumes ? onResume : onPause) {
                    Image(systemName: resumes ? "play" : "pause").font(.system(size: 12)).frame(width: 30, height: 32)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 8))
                .accessibilityLabel(Text(resumes ? "Resume" : "Pause"))
            }
            if item.state.isUnfinished || (item.state == .failed && item.retainedBytes != nil) {
                Button(action: onCancel) {
                    Image(systemName: "xmark").font(.system(size: 12)).frame(width: 30, height: 32)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 8))
                .accessibilityLabel(Text("Cancel"))
            }
        }
    }
}

enum FileHistoryPresentation {
    static func status(_ item: FileTransferItem, locale: Locale) -> String {
        let bundle = SkeinLinkUILocalization.bundle(for: locale)
        let key: String
        switch item.state {
        case .preparing: key = "Saving a local copy…"
        case .waiting: key = "Waiting for connection"
        case .queued: key = "Transfer queued"
        case .paused: key = "Transfer paused"
        case .inProgress:
            let progress = item.progress.isFinite ? min(1, max(0, item.progress)) : 0
            return String(format: String(localized: "Transferring · %lld%%", bundle: bundle, locale: locale), Int64(progress * 100))
        case .failed: key = "Transfer failed"
        case .cancelled: key = "Transfer cancelled"
        case .completed:
            key = item.direction == .sent ? "Sent to %@ · %@" : "Received from %@ · %@"
            return String(format: String(localized: String.LocalizationValue(key), bundle: bundle, locale: locale),
                          item.peerName, ByteCountFormatter.string(fromByteCount: item.sizeBytes, countStyle: .file))
        }
        return String(localized: String.LocalizationValue(key), bundle: bundle, locale: locale)
    }

    static func failure(_ item: FileTransferItem, locale: Locale) -> String? {
        guard item.state == .failed else { return nil }
        let diagnostic = item.error?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let code = diagnostic.components(separatedBy: ":").first?.uppercased() ?? ""
        let key: String
        switch code {
        case "UNREACHABLE":
            key = "Open Skein Link on the other device and check the connection, then try again."
        case "REJECTED":
            key = "Check that the devices are paired in Skein Link, then try again."
        case "INTERRUPTED":
            key = "The connection was interrupted. Wait for it to return, then try again."
        case "SERVER":
            key = "The other device could not receive the file. Check its free space and folder access, then try again."
        case "LOCAL", "THE SELECTED FILE IS NOT READABLE", "RETAINED UPLOAD SOURCE IS MISSING OR CHANGED":
            key = "Could not read or save the file on this Mac. Check the file and folder access, then try again."
        case "THE FILE SERVER IS NOT AVAILABLE":
            key = "Open Skein Link on the other device and check the connection, then try again."
        case "THE RECEIVED FOLDER ARCHIVE IS INVALID":
            key = "The received folder could not be opened. Try sending it again."
        default:
            key = "Could not transfer this file. Check the connection and try again."
        }
        return String(localized: String.LocalizationValue(key), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }
}

enum FileHistoryLocalActions {
    static func url(_ item: FileTransferItem) -> URL? { item.localPath.map { URL(fileURLWithPath: $0) } }
    static func exists(_ item: FileTransferItem) -> Bool {
        item.localPath.map { FileManager.default.fileExists(atPath: $0) } ?? false
    }
    static func reveal(_ item: FileTransferItem) {
        guard let url = url(item) else { return }
        if exists(item) { NSWorkspace.shared.activateFileViewerSelecting([url]) }
        else { NSWorkspace.shared.open(url.deletingLastPathComponent()) }
    }
}

struct FileHistoryDetailPanel: View {
    let item: FileTransferItem
    let onPause: () -> Void
    let onResume: () -> Void
    let onCancel: () -> Void
    @Environment(\.locale) private var locale
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            if item.fileName.count > 60 {
                Text(item.fileName)
                    .font(.system(size: 12)).textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
            }
            Text(FileHistoryPresentation.status(item, locale: locale))
                .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
            if item.state.isUnfinished || (item.state == .failed && item.retainedBytes != nil) {
                HStack {
                    FileHistoryControls(item: item, onPause: onPause, onResume: onResume, onCancel: onCancel)
                    Spacer()
                    Text(ByteCountFormatter.string(fromByteCount: item.sizeBytes, countStyle: .file)).font(.system(size: 11))
                }
                if [.inProgress, .queued, .paused].contains(item.state) {
                    HomeTaskProgress(waiting: false, value: item.progress).accessibilityLabel(Text("File transfer"))
                }
            }
            if let error = FileHistoryPresentation.failure(item, locale: locale) {
                Text(error).font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.dangerInk)
                    .fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
            }
            TransferFilePreview(item: item, detail: true)
            if item.state == .completed {
                VStack(spacing: 0) {
                    Text(item.direction == .sent ? "File sent to Android" : FileHistoryLocalActions.exists(item) ? "File ready to use" : "File unavailable on this Mac")
                        .font(.system(size: 16, weight: .semibold)).padding(.bottom, 9)
                    Text(item.direction == .sent ? "The file was delivered to your Android." : FileHistoryLocalActions.exists(item) ? "Open it in the default app on your Mac." : "It may have been moved or deleted. Check its folder in Finder.")
                        .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        .multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true)
                }.padding(.horizontal, 10).padding(.vertical, 10).frame(maxWidth: .infinity)
                if FileHistoryLocalActions.exists(item) {
                    RedesignActionButton(title: "Open file") {
                        if let url = FileHistoryLocalActions.url(item) { NSWorkspace.shared.open(url) }
                    }
                }
            }
            RedesignActionButton(title: "Show in Finder", primary: true) {
                FileHistoryLocalActions.reveal(item)
            }.disabled(item.localPath == nil)
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: item.state)
    }
}

struct PhoneFilesPanel: View {
    @ObservedObject var store: FileBrowserStore
    @State private var browserClientID = UUID()
    let onOpen: (StorageEntry) -> Void
    let onPreview: (StorageEntry) -> Void
    let onBack: () -> Void
    let onReload: () -> Void
    let onLoadMore: () -> Void
    let onFullBrowser: () -> Void
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.locale) private var locale

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            if store.locations.count > 1 {
                HStack(spacing: 8) {
                    Button(action: onBack) {
                        Image(systemName: "chevron.left").frame(width: 32, height: 32)
                    }.buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        .disabled(!store.canGoBack || store.isLoading).accessibilityLabel(Text("Back"))
                    Text(locationTitle).font(.system(size: 12, weight: .medium)).lineLimit(1).truncationMode(.middle).skeinLinkHeadingInset()
                    Spacer(minLength: 0)
                    Button(action: onReload) {
                        ZStack {
                            Image(systemName: "arrow.clockwise").opacity(store.isLoading ? 0 : 1)
                            if store.isLoading { ProgressView().controlSize(.small) }
                        }.frame(width: 32, height: 32)
                    }.buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        .disabled(store.isLoading).accessibilityLabel(Text("Refresh files"))
                }
            }
            if let error = store.error {
                Text(error).font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.dangerInk)
                    .fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
                RedesignActionButton(title: "Try again", action: onReload).disabled(store.isLoading)
            } else if !store.entries.isEmpty {
                RedesignList {
                    LazyVStack(spacing: 0) {
                        ForEach(Array(store.entries.enumerated()), id: \.element.id) { index, entry in
                            VStack(spacing: 0) {
                                Button { if entry.isDirectory { onOpen(entry) } else { onPreview(entry) } } label: {
                                    HStack(spacing: 11) {
                                        Image(systemName: entry.isDirectory ? "folder" : "doc").font(.system(size: 18)).frame(width: 22, height: 22)
                                        Text(entryTitle(entry)).font(.system(size: 12, weight: .semibold)).lineLimit(2).truncationMode(.middle)
                                            .frame(maxWidth: .infinity, alignment: .leading)
                                        Image(systemName: "chevron.right").font(.system(size: 11))
                                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.45))
                                    }.padding(13).frame(maxWidth: .infinity, minHeight: 58, alignment: .leading)
                                }.buttonStyle(RedesignButtonStyle(cornerRadius: 0))
                                    .disabled(store.isLoading || (!entry.isDirectory && store.isPreviewLoading))
                                if index != store.entries.indices.last { Divider().opacity(0.2) }
                            }
                        }
                    }
                }.id(store.currentLocation.id).transition(.opacity)
                    .animation(reduceMotion ? nil : RedesignMotion.hover, value: store.isLoading)
            } else {
                SkeinLinkEmptyState(symbol: "folder", title: "This folder is empty", detail: "Choose another folder or refresh the list.")
                    .frame(maxWidth: .infinity, minHeight: 120)
                    .opacity(store.isLoading ? 0 : 1).accessibilityHidden(store.isLoading)
                    .overlay {
                        if store.isLoading { SkeinLinkLoadingState(title: "Loading files…") }
                    }
                    .animation(reduceMotion ? nil : RedesignMotion.page, value: store.isLoading)
            }
            if store.isPreviewLoading {
                HStack(spacing: 10) { ProgressView().controlSize(.small); Text("Preparing preview…").font(.system(size: 12)) }.skeinLinkHeadingInset()
            }
            if store.hasMore && store.error == nil && (!store.isLoading || store.entries.count < store.totalCount) {
                RedesignActionButton(title: "Load more", action: onLoadMore).disabled(store.isLoading)
            }
            if store.locations.count == 1 && store.error == nil {
                RedesignActionButton(title: "Refresh files", action: onReload).disabled(store.isLoading)
                    .overlay(alignment: .trailing) {
                        if store.isLoading && !store.entries.isEmpty {
                            ProgressView().controlSize(.small).padding(.trailing, 13).allowsHitTesting(false)
                        }
                    }
            }
            RedesignActionButton(title: "Open full file browser", action: onFullBrowser)
        }
        .onAppear { store.browserClientOpened(browserClientID) }
        .onDisappear { store.browserClientClosed(browserClientID) }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .preference(key: RedesignPanelPage.self, value: "phone-files:" + store.currentLocation.id)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: store.currentLocation.id)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: store.error)
    }

    private func entryTitle(_ entry: StorageEntry) -> String {
        if entry.entryId == "media:all" { return localized("Photos & Videos") }
        if entry.entryId.hasPrefix("volume-"), entry.name == "Internal storage" { return localized("Internal storage") }
        return entry.name
    }

    private var locationTitle: String {
        if store.currentLocation.id == "media:all" { return localized("Photos & Videos") }
        if store.currentLocation.id.hasPrefix("volume-"), store.currentLocation.name == "Internal storage" { return localized("Internal storage") }
        return store.currentLocation.name
    }

    private func localized(_ key: String) -> String {
        String(localized: String.LocalizationValue(key), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }
}
