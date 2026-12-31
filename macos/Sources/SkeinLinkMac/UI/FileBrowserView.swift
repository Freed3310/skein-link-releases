import AppKit
import SwiftUI
import UniformTypeIdentifiers

enum FileBrowserViewMode: String, CaseIterable, Identifiable {
    case largeIcons
    case smallIcons
    case list

    static let preferenceKey = "skeinlink.fileBrowser.viewMode"
    static let mediaPreferenceKey = "skeinlink.fileBrowser.mediaViewMode"
    static let defaultValue = FileBrowserViewMode.list
    static let mediaDefaultValue = FileBrowserViewMode.largeIcons

    var id: String { rawValue }

    var title: LocalizedStringKey {
        switch self {
        case .largeIcons: "Large icons"
        case .smallIcons: "Small icons"
        case .list: "List"
        }
    }

    var symbol: String {
        switch self {
        case .largeIcons: "square.grid.2x2"
        case .smallIcons: "square.grid.3x3"
        case .list: "list.bullet"
        }
    }

    static func resolve(_ rawValue: String) -> FileBrowserViewMode {
        FileBrowserViewMode(rawValue: rawValue) ?? defaultValue
    }
}

struct FileBrowserView: View {
    @ObservedObject var server: SkeinLinkServer
    @ObservedObject var store: FileBrowserStore
    @ObservedObject var transferStore: FileTransferStore
    @ObservedObject var destinationStore: FileStorageSettingsStore
    let onInitialLoad: () -> Void
    let onOpen: (StorageEntry) -> Void
    let onOpenSidebar: (StorageEntry) -> Void
    let onSelectMediaKind: (MediaKind) -> Void
    let onClose: () -> Void
    let onBack: () -> Void
    let onForward: () -> Void
    let onReload: () -> Void
    let onLoadMore: () -> Void
    let onBreadcrumb: (Int) -> Void
    let onDownload: (StorageEntry) -> Void
    let onPreview: (StorageEntry) -> Void
    let onSelectDestination: () -> Void
    let onUpload: ([URL]) -> Void
    let onThumbnail: (StorageEntry) -> Void
    let onCopy: () -> Void
    let onPaste: () -> Void
    let onDuplicate: () -> Void
    let onRename: (String) -> Void
    let onDelete: () -> Void

    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.locale) private var locale
    @State private var showsRename = false
    @State private var renameText = ""
    @State private var showsDeleteConfirmation = false
    @State private var isSelectionMode = false
    @State private var isDropTarget = false
    @AppStorage(FileBrowserViewMode.preferenceKey)
    private var persistedViewMode = FileBrowserViewMode.defaultValue.rawValue
    @AppStorage(FileBrowserViewMode.mediaPreferenceKey)
    private var persistedMediaViewMode = FileBrowserViewMode.mediaDefaultValue.rawValue

    var body: some View {
        Group {
            if server.isBleOnlyConnection {
                bleOnlyState
                    .transition(.opacity)
            } else {
                VStack(spacing: 0) {
                    browserToolbar
                    if store.isMediaDirectory {
                        mediaKindPicker
                            .transition(.move(edge: .top).combined(with: .opacity))
                    }
                    SettingsDivider()
                    HStack(spacing: 0) {
                        sidebar
                        SettingsDivider()
                        fileList
                    }
                    SettingsDivider()
                    footer
                }
                .transition(.opacity)
                .animation(reduceMotion ? nil : RedesignMotion.panel, value: store.isMediaDirectory)
            }
        }
        .animation(reduceMotion ? nil : RedesignMotion.panel, value: server.isBleOnlyConnection)
        .frame(minWidth: 760, minHeight: 520)
        .skeinLinkWindowGlassSurface()
        .overlay {
            if isDropTarget {
                RoundedRectangle(cornerRadius: 22, style: .continuous)
                    .stroke(SkeinLinkPalette.brandInk, style: StrokeStyle(lineWidth: 3, dash: [8]))
                    .padding(12)
                    .allowsHitTesting(false)
            }
        }
        .dropDestination(for: URL.self) { urls, _ in
            let files = acceptedUploadURLs(urls)
            guard !files.isEmpty, !store.currentLocation.id.isEmpty else { return false }
            onUpload(files)
            return true
        } isTargeted: { isDropTarget = $0 }
        .onAppear {
            if !server.isBleOnlyConnection, store.entries.isEmpty, !store.isLoading { onInitialLoad() }
        }
        .onChange(of: server.isBleOnlyConnection) { isBleOnly in
            if !isBleOnly { onInitialLoad() }
        }
        .onChange(of: store.searchQuery) { _ in
            guard !server.isBleOnlyConnection else { return }
            onLoadMore()
        }
        .alert("Rename", isPresented: $showsRename) {
            TextField("Name", text: $renameText)
            Button("Cancel", role: .cancel) {}
            Button("Rename") { onRename(renameText) }
                .disabled(renameText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
        }
        .alert("Delete selected items?", isPresented: $showsDeleteConfirmation) {
            Button("Cancel", role: .cancel) {}
            Button("Delete", role: .destructive, action: onDelete)
        } message: {
            Text("This action cannot be undone on Android.")
        }
    }

    private var bleOnlyState: some View {
        VStack(spacing: 14) {
            Image(systemName: "wifi.exclamationmark")
                .font(.system(size: 34, weight: .light))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.68))
            Text("You're connected over Bluetooth right now. Connect over Wi-Fi or plug in a cable.")
                .font(.system(size: 15, weight: .medium))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.72))
                .multilineTextAlignment(.center)
                .frame(maxWidth: 430)
        }
        .padding(32)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var browserToolbar: some View {
        VStack(spacing: 16) {
            HStack(spacing: 12) {
                Button(action: onClose) {
                    Image(systemName: "chevron.left").font(.system(size: 14))
                        .frame(width: 34, height: 34)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                .accessibilityLabel(Text("Back"))
                VStack(alignment: .leading, spacing: 4) {
                    Text("File manager").font(.system(size: 19, weight: .semibold))
                    Text(server.androidDeviceName).font(.system(size: 11))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }.skeinLinkHeadingInset()
                Spacer()
                toolbarButton(symbol: "arrow.clockwise", enabled: true, action: onReload)
                    .help("Reload")
                toolbarButton(symbol: "square.and.arrow.up", enabled: !store.currentLocation.id.isEmpty && !store.isLoading) {
                    chooseFilesToUpload()
                }
                .help("Upload files")
                viewModeMenu
                toolbarButton(symbol: isSelectionMode ? "checkmark.circle.fill" : "checkmark.circle", enabled: true) {
                    isSelectionMode.toggle()
                    if !isSelectionMode { store.clearSelection() }
                }
                .help(isSelectionMode ? uiString("Exit selection mode") : uiString("Select multiple"))
            }
            HStack(spacing: 10) {
                toolbarButton(symbol: "chevron.left", enabled: store.canGoBack, action: onBack)
                    .help("Back")
                toolbarButton(symbol: "chevron.right", enabled: store.canGoForward, action: onForward)
                    .help("Forward")
                HStack(spacing: 4) {
                    ForEach(Array(store.locations.enumerated()), id: \.offset) { index, item in
                        if index > 0 {
                            Image(systemName: "chevron.right").font(.system(size: 9))
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        }
                        Button { onBreadcrumb(index) } label: {
                            Text(item.name).font(.system(size: 12, weight: .semibold))
                                .lineLimit(1).padding(.horizontal, 8).frame(minHeight: 34)
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        .disabled(index == store.locations.count - 1 || store.isLoading)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                DesktopTextField(title: "Search this folder", text: $store.searchQuery, symbol: "magnifyingglass")
                    .frame(width: 210)
            }
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .padding(.horizontal, 20).padding(.top, 30).padding(.bottom, 18)
    }

    private func chooseFilesToUpload() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = true
        if store.isMediaDirectory { panel.allowedContentTypes = [.image, .movie] }
        panel.prompt = String(localized: "Upload")
        guard panel.runModal() == .OK else { return }
        onUpload(acceptedUploadURLs(panel.urls))
    }

    private func acceptedUploadURLs(_ urls: [URL]) -> [URL] {
        guard store.isMediaDirectory else { return urls.filter(\.isFileURL) }
        return urls.filter { url in
            guard url.isFileURL,
                  let type = try? url.resourceValues(forKeys: [.contentTypeKey]).contentType else { return false }
            return type.conforms(to: .image) || type.conforms(to: .movie)
        }
    }

    private var mediaKindPicker: some View {
        HStack(spacing: 10) {
            HStack(spacing: 3) {
                ForEach(MediaKind.allCases) { kind in
                    Button {
                        onSelectMediaKind(kind)
                    } label: {
                        Text(kind.title)
                            .font(.system(size: 12.5, weight: store.selectedMediaKind == kind ? .semibold : .medium))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(store.selectedMediaKind == kind ? 0.95 : 0.62))
                            .frame(minWidth: 66, minHeight: 30)
                            .padding(.horizontal, 5)
                            .background(
                                RoundedRectangle(cornerRadius: 8, style: .continuous)
                                    .fill(store.selectedMediaKind == kind ? SkeinLinkPalette.onSurface.opacity(0.14) : .clear)
                            )
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                    .disabled(store.isLoading)
                }
            }
            .padding(4)
            .background(SkeinLinkPalette.onSurface.opacity(0.065), in: RoundedRectangle(cornerRadius: 11, style: .continuous))
            Spacer()
        }
        .padding(.horizontal, 20)
        .padding(.vertical, 10)
    }

    private var sidebar: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 8) {
                Text(server.androidDeviceName.uppercased())
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .padding(.horizontal, 12).skeinLinkHeadingInset()
                    .padding(.top, 18)

                ForEach(store.rootEntries) { entry in
                    sidebarButton(entry, symbol: entry.entryId.hasPrefix("media:") ? "photo.on.rectangle" : "internaldrive")
                }

                if !store.shortcutEntries.isEmpty {
                    SettingsDivider().padding(.vertical, 5)
                    ForEach(store.shortcutEntries) { entry in
                        sidebarButton(entry, symbol: sidebarSymbol(for: entry.name))
                    }
                }
            }
            .padding(.horizontal, 14)
            .padding(.bottom, 18)
        }
        .frame(width: 220)
        .skeinLinkRowSurface(cornerRadius: 13)
        .padding(EdgeInsets(top: 20, leading: 20, bottom: 20, trailing: 0))
    }

    private var fileList: some View {
        VStack(spacing: 0) {
            if viewMode == .list {
                HStack(spacing: 12) {
                    sortHeader("NAME", field: .name).frame(maxWidth: .infinity, alignment: .leading)
                    sortHeader("SIZE", field: .size).frame(width: 100, alignment: .trailing)
                    sortHeader("MODIFIED", field: .modified).frame(width: 150, alignment: .trailing)
                }
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .padding(.horizontal, 22)
                .frame(height: 42)
                SettingsDivider()
            }

            if store.error != nil, store.entries.isEmpty {
                VStack(spacing: 12) {
                    Image(systemName: "externaldrive.badge.exclamationmark")
                        .font(.system(size: 30, weight: .light))
                    Text("Files unavailable")
                        .font(.headline)
                    Text("Check the connection and file access permission on Android")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                    SettingsActionButton(title: "Try again", action: onInitialLoad)
                }
                .padding(24)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if store.isLoading, store.entries.isEmpty {
                ProgressView("Loading files…")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if !store.searchQuery.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
                      store.filteredEntries.isEmpty, store.isLoading {
                ProgressView("Searching…")
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if !store.searchQuery.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
                      store.filteredEntries.isEmpty, !store.isLoading {
                VStack(spacing: 10) {
                    Image(systemName: "magnifyingglass")
                        .font(.system(size: 28, weight: .light))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.52))
                    Text("No results found")
                        .font(.system(size: 15, weight: .semibold))
                    Text("Try changing your search")
                        .font(.system(size: 12.5))
                        .foregroundStyle(.secondary)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if store.entries.isEmpty {
                VStack(spacing: 10) {
                    Image(systemName: "folder")
                        .font(.system(size: 30, weight: .light))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.52))
                    Text("This folder is empty")
                        .font(.system(size: 15, weight: .semibold))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.72))
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                entriesView
            }
        }
        .animation(reduceMotion ? nil : RedesignMotion.page, value: persistedViewMode)
        .animation(reduceMotion ? nil : RedesignMotion.page, value: persistedMediaViewMode)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    @ViewBuilder
    private var entriesView: some View {
        if store.isAlbumsIndex {
            folderEntriesView
        } else if store.isMediaDirectory, viewMode != .list {
            mediaGrid
        } else {
            folderEntriesView
        }
    }

    private var mediaGrid: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 18) {
                ForEach(mediaSections, id: \.title) { section in
                    VStack(alignment: .leading, spacing: 12) {
                        Text(section.title)
                            .font(.system(size: 11, weight: .semibold))
                            .kerning(0.4)
                            .textCase(.uppercase)
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                        LazyVGrid(
                            columns: mediaGridColumns,
                            spacing: mediaGridSpacing
                        ) {
                            ForEach(section.entries) { entry in
                                mediaTile(entry)
                            }
                        }
                    }
                }
                loadMoreIndicator
            }
            .padding(16)
        }
    }

    private var mediaGridColumns: [GridItem] {
        switch viewMode {
        case .largeIcons:
            [GridItem(.adaptive(minimum: 126, maximum: 170), spacing: 12)]
        case .smallIcons:
            [GridItem(.adaptive(minimum: 84, maximum: 112), spacing: 12)]
        case .list:
            []
        }
    }

    private var mediaGridSpacing: CGFloat { 12 }

    private var mediaPreviewSize: CGFloat { viewMode == .largeIcons ? 132 : 86 }

    private func mediaTile(_ entry: StorageEntry) -> some View {
        let selected = store.selectedEntryIDs.contains(entry.entryId)
        let content = VStack(spacing: 7) {
            preview(entry, size: mediaPreviewSize)
            if entry.isDirectory {
                Text(entry.displayName)
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.78))
                    .lineLimit(1)
            }
        }
            .frame(maxWidth: .infinity, minHeight: mediaPreviewSize + (entry.isDirectory ? 22 : 0))
            .overlay(alignment: .topLeading) {
                if isSelectionMode {
                    selectionMark(selected: selected)
                        .padding(6)
                }
            }
            .overlay(alignment: .bottomTrailing) {
                if entry.isVideo {
                    Image(systemName: "play.fill")
                        .font(.system(size: 9, weight: .bold))
                        .foregroundStyle(SkeinLinkPalette.onSurface)
                        .padding(4)
                        .background(Circle().fill(.black.opacity(0.55)))
                        .padding(5)
                }
            }
            .overlay(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .stroke(selected ? SkeinLinkPalette.selectionInk : SkeinLinkPalette.onSurface.opacity(0.1), lineWidth: selected ? 2 : 1)
            )
            .help(entry.name)
        return interactiveEntry(content, entry: entry)
    }

    private var mediaSections: [(title: String, entries: [StorageEntry])] {
        if store.isAlbumsIndex {
            return [(title: String(localized: "Albums"), entries: store.filteredEntries)]
        }
        let formatter = DateFormatter()
        formatter.dateStyle = .medium
        formatter.timeStyle = .none
        formatter.doesRelativeDateFormatting = true
        var order: [String] = []
        var grouped: [String: [StorageEntry]] = [:]
        for entry in store.filteredEntries where !entry.isDirectory {
            let title = formatter.string(from: Date(timeIntervalSince1970: TimeInterval(entry.captureDate) / 1000))
            if grouped[title] == nil { order.append(title) }
            grouped[title, default: []].append(entry)
        }
        return order.map { (title: $0, entries: grouped[$0] ?? []) }
    }

    @ViewBuilder
    private var folderEntriesView: some View {
        switch viewMode {
        case .list:
            ScrollView {
                LazyVStack(spacing: 0) {
                    ForEach(store.filteredEntries) { entry in
                        fileRow(entry)
                        SettingsDivider().padding(.leading, 56)
                    }
                    loadMoreIndicator
                }
                .padding(.horizontal, 12)
            }
        case .largeIcons:
            iconGrid(
                columns: [GridItem(.adaptive(minimum: 126, maximum: 170), spacing: 12)],
                spacing: 12,
                large: true
            )
        case .smallIcons:
            iconGrid(
                columns: [GridItem(.adaptive(minimum: 180, maximum: 240), spacing: 8)],
                spacing: 8,
                large: false
            )
        }
    }

    private func iconGrid(columns: [GridItem], spacing: CGFloat, large: Bool) -> some View {
        ScrollView {
            LazyVGrid(columns: columns, spacing: spacing) {
                ForEach(store.filteredEntries) { entry in
                    if large {
                        largeIconCell(entry)
                    } else {
                        smallIconCell(entry)
                    }
                }
            }
            .padding(16)
            loadMoreIndicator
        }
    }

    @ViewBuilder
    private var loadMoreIndicator: some View {
        if store.hasMore {
            ProgressView()
                .controlSize(.small)
                .padding(.vertical, 14)
                .frame(maxWidth: .infinity)
                .onAppear(perform: onLoadMore)
        }
    }

    private var footer: some View {
        HStack(spacing: 8) {
            Text(footerStatus)
                .font(.system(size: 11))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .lineLimit(1).skeinLinkHeadingInset()
            Spacer()
            actionButton(
                symbol: "eye",
                help: String(localized: "Preview"),
                enabled: store.selectedEntry.map { !$0.isDirectory } == true && !store.isPreviewLoading
            ) {
                if let entry = store.selectedEntry { onPreview(entry) }
            }
            actionButton(symbol: "doc.on.doc", help: String(localized: "Copy"), enabled: !store.selectedEntryIDs.isEmpty, action: onCopy)
            actionButton(
                symbol: "doc.on.clipboard",
                help: String(localized: "Paste"),
                enabled: !store.copiedEntryIDs.isEmpty && !store.currentLocation.id.isEmpty,
                action: onPaste
            )
            actionButton(symbol: "plus.square.on.square", help: String(localized: "Duplicate"), enabled: !store.selectedEntryIDs.isEmpty, action: onDuplicate)
            actionButton(symbol: "pencil", help: String(localized: "Rename"), enabled: store.selectedEntry != nil) {
                renameText = store.selectedEntry?.name ?? ""
                showsRename = true
            }
            actionButton(symbol: "trash", help: String(localized: "Delete"), enabled: !store.selectedEntryIDs.isEmpty) {
                showsDeleteConfirmation = true
            }
            Button(action: onSelectDestination) {
                Text(String(format: uiString("Saves to %@"), transferDestination))
                    .font(.system(size: 11))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .lineLimit(1).padding(8).frame(maxWidth: 120, minHeight: 34)
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 10))
            Button {
                store.selectedEntries.forEach(onDownload)
            } label: {
                Text(downloadButtonTitle)
                    .font(.system(size: 12, weight: .semibold))
                    .padding(.horizontal, 12).frame(minWidth: 104, minHeight: 41)
                    .foregroundStyle(SkeinLinkPalette.primaryActionLabel)
                    .background(SkeinLinkPalette.primaryActionFill, in: RoundedRectangle(cornerRadius: 11))
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 11, primary: true))
            .disabled(
                store.selectedEntries.isEmpty ||
                    !store.activeDownloadTransferIDs.isEmpty
            )
        }
        .padding(.horizontal, 22)
        .frame(height: 62)
    }

    private func fileRow(_ entry: StorageEntry) -> some View {
        let selected = store.selectedEntryIDs.contains(entry.entryId)
        let content = HStack(spacing: 12) {
            if isSelectionMode {
                selectionMark(selected: selected)
            }
            preview(entry, size: 32)
            Text(entry.displayName)
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(SkeinLinkPalette.onSurface)
                .lineLimit(1)
                .frame(maxWidth: .infinity, alignment: .leading)
            Text(entry.isDirectory ? "–" : ByteCountFormatter.string(fromByteCount: entry.sizeBytes, countStyle: .file))
                .frame(width: 100, alignment: .trailing)
            Text(formattedDate(entry.modifiedAt))
                .frame(width: 150, alignment: .trailing)
        }
        .font(.system(size: 11))
        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.72))
        .padding(.horizontal, 13)
        .frame(height: 58)
        .contentShape(Rectangle())
        .background(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .fill(selected ? SkeinLinkPalette.onSurface.opacity(0.13) : .clear)
        )
        return interactiveEntry(content, entry: entry)
    }

    private func largeIconCell(_ entry: StorageEntry) -> some View {
        let selected = store.selectedEntryIDs.contains(entry.entryId)
        let content = ZStack(alignment: .topLeading) {
            VStack(spacing: 9) {
                preview(entry, size: 72)
                Text(entry.displayName)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.84))
                    .lineLimit(2)
                    .multilineTextAlignment(.center)
                if !entry.isDirectory {
                    Text(ByteCountFormatter.string(fromByteCount: entry.sizeBytes, countStyle: .file))
                        .font(.system(size: 10.5))
                        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                }
            }
            .frame(maxWidth: .infinity)

            if isSelectionMode {
                selectionMark(selected: selected)
                    .padding(2)
            }
        }
        .padding(10)
        .frame(maxWidth: .infinity, minHeight: 132, alignment: .top)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(selected ? SkeinLinkPalette.onSurface.opacity(0.13) : SkeinLinkPalette.onSurface.opacity(0.035))
        )
        return interactiveEntry(content, entry: entry)
    }

    private func smallIconCell(_ entry: StorageEntry) -> some View {
        let selected = store.selectedEntryIDs.contains(entry.entryId)
        let content = HStack(spacing: 9) {
            if isSelectionMode {
                selectionMark(selected: selected)
            }
            preview(entry, size: 28)
            Text(entry.displayName)
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.8))
                .lineLimit(1)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 9)
        .frame(maxWidth: .infinity, minHeight: 42)
        .background(
            RoundedRectangle(cornerRadius: 9, style: .continuous)
                .fill(selected ? SkeinLinkPalette.onSurface.opacity(0.13) : SkeinLinkPalette.onSurface.opacity(0.035))
        )
        return interactiveEntry(content, entry: entry)
    }

    private func interactiveEntry<Content: View>(_ content: Content, entry: StorageEntry) -> some View {
        content
            .contentShape(Rectangle())
            .modifier(DesktopRowHover())
            .overlay {
                FileBrowserRowClickView(
                    onClick: { handleEntryClick(entry, modifiers: $0) },
                    onDoubleClick: { handleEntryDoubleClick(entry) },
                    onPreview: { handleEntryPreview(entry) }
                )
            }
            .contextMenu {
                Button("Copy") {
                    selectForContextMenu(entry)
                    onCopy()
                }
                Button("Duplicate") {
                    selectForContextMenu(entry)
                    onDuplicate()
                }
                if store.selectedEntryIDs.isEmpty || store.selectedEntryIDs.contains(entry.entryId) {
                    Button("Rename") {
                        store.select(entry)
                        renameText = entry.name
                        showsRename = true
                    }
                }
                Divider()
                Button("Delete", role: .destructive) {
                    selectForContextMenu(entry)
                    showsDeleteConfirmation = true
                }
            }
            .onAppear { onThumbnail(entry) }
    }

    private func selectionMark(selected: Bool) -> some View {
        Image(systemName: selected ? "checkmark.square.fill" : "square")
            .font(.system(size: 16, weight: .medium))
            .foregroundStyle(selected ? SkeinLinkPalette.selectionInk : SkeinLinkPalette.onSurface.opacity(0.52))
            .frame(width: 20)
    }

    private func handleEntryClick(_ entry: StorageEntry, modifiers: NSEvent.ModifierFlags) {
        if isSelectionMode {
            store.select(entry, modifiers: [.command])
        } else if entry.isDirectory, !modifiers.contains(.command), !modifiers.contains(.shift) {
            onOpen(entry)
        } else if store.isMediaDirectory, modifiers.isEmpty,
                  store.selectedEntryIDs == Set([entry.entryId]) {
            store.clearSelection()
        } else {
            store.select(entry, modifiers: modifiers)
        }
    }

    private func handleEntryPreview(_ entry: StorageEntry) {
        guard !entry.isDirectory else { return }
        if store.selectedEntryIDs != Set([entry.entryId]) { store.select(entry) }
        onPreview(entry)
    }

    private func handleEntryDoubleClick(_ entry: StorageEntry) {
        guard !entry.isDirectory else { return }
        if store.selectedEntryIDs != Set([entry.entryId]) { store.select(entry) }
        onDownload(entry)
    }

    private func sidebarButton(_ entry: StorageEntry, symbol: String) -> some View {
        Button { onOpenSidebar(entry) } label: {
            HStack(spacing: 10) {
                Image(systemName: symbol).frame(width: 20)
                Text(entry.displayName).lineLimit(1)
                Spacer()
            }
            .font(.system(size: 12, weight: .semibold))
            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.8))
            .padding(.horizontal, 11)
            .frame(minHeight: 44)
            .background(
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .fill(store.currentLocation.id == entry.entryId ? SkeinLinkPalette.onSurface.opacity(0.08) : .clear)
            )
            .contentShape(Rectangle())
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
    }

    private func toolbarButton(symbol: String, enabled: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 12, weight: .semibold))
                .frame(width: 34, height: 34)
                .background(SkeinLinkPalette.onSurface.opacity(enabled ? 0.08 : 0.035), in: RoundedRectangle(cornerRadius: 9))
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
        .disabled(!enabled)
        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(enabled ? 0.8 : 0.28))
    }

    private var viewModeMenu: some View {
        Menu {
            ForEach(FileBrowserViewMode.allCases) { mode in
                Button {
                    if store.isMediaDirectory {
                        persistedMediaViewMode = mode.rawValue
                    } else {
                        persistedViewMode = mode.rawValue
                    }
                } label: {
                    HStack {
                        Label(mode.title, systemImage: mode.symbol)
                        if viewMode == mode {
                            Image(systemName: "checkmark")
                        }
                    }
                }
            }
        } label: {
            Image(systemName: viewMode.symbol)
                .font(.system(size: 12, weight: .semibold))
                .frame(width: 34, height: 34)
                .background(SkeinLinkPalette.onSurface.opacity(0.08), in: RoundedRectangle(cornerRadius: 9))
        }
        .menuStyle(.borderlessButton)
        .fixedSize()
        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.8))
        .help("View")
    }

    private func actionButton(symbol: String, help: String, enabled: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 12, weight: .medium))
                .frame(width: 32, height: 32)
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
        .foregroundStyle(SkeinLinkPalette.onSurface.opacity(enabled ? 0.72 : 0.25))
        .disabled(!enabled || store.isMutating)
        .help(help)
    }

    private func preview(_ entry: StorageEntry, size: CGFloat) -> some View {
        FileBrowserThumbnailView(
            thumbnail: store.thumbnail(for: entry.entryId), symbol: fileSymbol(entry),
            symbolSize: max(14, size * 0.5),
            tint: entry.isDirectory ? SkeinLinkPalette.brandInk : SkeinLinkPalette.onSurface.opacity(0.78),
            cornerRadius: max(6, size * 0.14)
        )
        .frame(width: size, height: size)
    }

    private var viewMode: FileBrowserViewMode {
        FileBrowserViewMode.resolve(store.isMediaDirectory ? persistedMediaViewMode : persistedViewMode)
    }

    private func sortHeader(_ title: LocalizedStringKey, field: FileBrowserSortField) -> some View {
        Button { store.setSort(field) } label: {
            HStack(spacing: 4) {
                Text(title)
                if store.sortField == field {
                    Image(systemName: store.sortAscending ? "chevron.up" : "chevron.down")
                        .font(.system(size: 8, weight: .bold))
                }
            }.padding(.horizontal, 8).frame(minHeight: 32)
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
    }

    private func uiString(_ key: String) -> String {
        SkeinLinkUILocalization.string(key, locale: locale)
    }

    private var activeTransfer: FileTransferItem? {
        guard let id = store.activeDownloadTransferID else { return nil }
        return transferStore.items.first { $0.id == id && $0.state == .inProgress }
    }

    private var downloadButtonTitle: String {
        guard let activeTransfer else { return String(localized: "Download") }
        return "\(Int((activeTransfer.progress * 100).rounded()))%"
    }

    private var footerStatus: String {
        if store.error != nil { return String(localized: "Files are unavailable") }
        if let name = store.lastDownloadedName { return String(format: String(localized: "Downloaded %@"), name) }
        let selectedCount = store.selectedEntryIDs.count
        return String(localized: "\(Int64(store.totalCount)) items · \(Int64(selectedCount)) selected")
    }

    private var transferDestination: String {
        destinationStore.displayPath
    }

    private func fileSymbol(_ entry: StorageEntry) -> String {
        if entry.isDirectory { return "folder" }
        if entry.mimeType.hasPrefix("image/") { return "photo" }
        if entry.mimeType.hasPrefix("video/") { return "video" }
        if entry.mimeType.hasPrefix("audio/") { return "music.note" }
        if entry.mimeType == "application/pdf" { return "doc.richtext" }
        return "doc"
    }

    private func sidebarSymbol(for name: String) -> String {
        switch name.lowercased() {
        case "download", "downloads": return "arrow.down.to.line"
        case "dcim", "pictures": return "photo"
        case "music": return "music.note"
        case "movies": return "video"
        default: return "doc"
        }
    }

    private func formattedDate(_ milliseconds: Int64) -> String {
        guard milliseconds > 0 else { return "–" }
        return Date(timeIntervalSince1970: TimeInterval(milliseconds) / 1_000)
            .formatted(date: .abbreviated, time: .shortened)
    }

    private func selectForContextMenu(_ entry: StorageEntry) {
        if !store.selectedEntryIDs.contains(entry.entryId) {
            store.select(entry)
        }
    }
}

struct FileBrowserRowClickView: NSViewRepresentable {
    let onClick: (NSEvent.ModifierFlags) -> Void
    let onDoubleClick: () -> Void
    let onPreview: () -> Void

    init(
        onClick: @escaping (NSEvent.ModifierFlags) -> Void,
        onDoubleClick: @escaping () -> Void,
        onPreview: @escaping () -> Void
    ) {
        self.onClick = onClick
        self.onDoubleClick = onDoubleClick
        self.onPreview = onPreview
    }

    init(
        onClick: @escaping (NSEvent.ModifierFlags) -> Void,
        onPreview: @escaping () -> Void
    ) {
        self.init(onClick: onClick, onDoubleClick: {}, onPreview: onPreview)
    }

    func makeNSView(context: Context) -> ClickView {
        ClickView(onClick: onClick, onDoubleClick: onDoubleClick, onPreview: onPreview)
    }

    func updateNSView(_ nsView: ClickView, context: Context) {
        nsView.onClick = onClick
        nsView.onDoubleClick = onDoubleClick
        nsView.onPreview = onPreview
    }

    final class ClickView: NSView {
        var onClick: (NSEvent.ModifierFlags) -> Void
        var onDoubleClick: () -> Void
        var onPreview: () -> Void

        override var acceptsFirstResponder: Bool { true }

        init(
            onClick: @escaping (NSEvent.ModifierFlags) -> Void,
            onDoubleClick: @escaping () -> Void,
            onPreview: @escaping () -> Void
        ) {
            self.onClick = onClick
            self.onDoubleClick = onDoubleClick
            self.onPreview = onPreview
            super.init(frame: .zero)
        }

        convenience init(
            onClick: @escaping (NSEvent.ModifierFlags) -> Void,
            onPreview: @escaping () -> Void
        ) {
            self.init(onClick: onClick, onDoubleClick: {}, onPreview: onPreview)
        }

        @available(*, unavailable)
        required init?(coder: NSCoder) {
            fatalError("init(coder:) has not been implemented")
        }

        override func mouseDown(with event: NSEvent) {
            window?.makeFirstResponder(self)
            if event.clickCount == 2 {
                onDoubleClick()
            } else {
                onClick(event.modifierFlags.intersection(.deviceIndependentFlagsMask))
            }
        }

        override func keyDown(with event: NSEvent) {
            if event.keyCode == 49 {
                onPreview()
            } else {
                super.keyDown(with: event)
            }
        }
    }
}
