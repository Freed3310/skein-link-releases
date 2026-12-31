import AppKit
import SwiftUI

extension Notification.Name {
    static let focusClipboardHistorySearch = Notification.Name("skeinlink.focusClipboardHistorySearch")
}

struct ClipboardHistoryView: View {
    @Environment(\.floatingNavigationInset) private var navigationInset
    @ObservedObject var store: ClipboardHistoryStore
    var onCopy: (ClipboardHistoryEntry) -> Void
    var onClear: (Bool) -> Void = { _ in }
    var localDeviceName: String = Host.current().localizedName ?? "Mac"
    var remoteDeviceName: String = "Android"
    @State private var query = ""
    @State private var searchRequested = false
    @FocusState private var searchFocused: Bool
    @Environment(\.locale) private var locale
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private var canClear: Bool { store.entries.contains { !$0.isPinned } }

    private var filtered: [ClipboardHistoryEntry] {
        guard !query.isEmpty else { return store.entries }
        return store.entries.filter {
            ($0.isOneTimeCode == true
                ? uiString("Verification code").localizedCaseInsensitiveContains(query)
                : $0.text.localizedCaseInsensitiveContains(query))
                || uiString($0.contentKind.rawValue).localizedCaseInsensitiveContains(query)
        }
    }

    var body: some View {
        ScrollViewReader { proxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 0) {
                    RedesignPageHeader(title: "Clipboard page") {
                        if !store.entries.isEmpty {
                            Button {
                                withAnimation(reduceMotion ? nil : RedesignMotion.panel) { store.clear() }
                                onClear(store.entries.contains { $0.isPinned })
                            } label: {
                                Text("Clear").font(.system(size: 11))
                                    .padding(.horizontal, 9).frame(minHeight: 32)
                            }
                            .buttonStyle(RedesignButtonStyle(cornerRadius: 8, hoverOpacity: 0.105))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            .disabled(!canClear)
                            .help("Pinned entries stay when history is cleared.")
                            .accessibilityIdentifier("clipboard-clear")
                        }
                    }
                    .id("clipboard-search-top")

                    if !store.entries.isEmpty {
                        RedesignPageDescription(text: "Text and photos from both devices. Pinned entries stay when clearing.")
                    }

                    if !store.entries.isEmpty || !query.isEmpty || searchRequested {
                        HStack(spacing: 9) {
                            Image(systemName: "magnifyingglass").font(.system(size: 13))
                                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            TextField("Search…", text: $query)
                                .textFieldStyle(.plain).font(.system(size: 12))
                                .focused($searchFocused).accessibilityLabel(Text("Search clipboard"))
                        }
                        .padding(.horizontal, 12).frame(minHeight: 41)
                        .skeinLinkRowSurface(cornerRadius: 11)
                        .overlay {
                            RoundedRectangle(cornerRadius: 11).stroke(SkeinLinkPalette.selectionInk, lineWidth: searchFocused ? 2 : 0)
                        }
                        .padding(.bottom, 17)
                    }

                    if store.entries.isEmpty && store.isLoading {
                        ProgressView().frame(maxWidth: .infinity, minHeight: 150)
                    } else if store.entries.isEmpty {
                        ClipboardHistoryEmptyState()
                    } else if filtered.isEmpty {
                        ClipboardHistoryEmptyState(symbol: "magnifyingglass", title: "No matches", detail: "Try a different search")
                    } else {
                        LazyVStack(alignment: .leading, spacing: 18) {
                            let pinned = filtered.filter(\.isPinned)
                            let recent = filtered.filter { !$0.isPinned }
                            if !pinned.isEmpty { historyGroup("Pinned", entries: pinned) }
                            if !recent.isEmpty { historyGroup("Recent clipboard entries", entries: recent) }
                            Text("Click an entry to copy it again.")
                                .font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                                .fixedSize(horizontal: false, vertical: true).lineSpacing(4).skeinLinkHeadingInset()
                        }
                    }
                }
                .padding(.bottom, navigationInset)
            }
            .scrollIndicators(.hidden)
            .foregroundStyle(SkeinLinkPalette.onSurface)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .animation(reduceMotion ? nil : RedesignMotion.panel, value: store.entries)
            .onReceive(NotificationCenter.default.publisher(for: .focusClipboardHistorySearch)) { _ in
                searchRequested = true
                DispatchQueue.main.async {
                    withAnimation(reduceMotion ? nil : RedesignMotion.panel) {
                        proxy.scrollTo("clipboard-search-top", anchor: .top)
                    }
                    searchFocused = true
                }
            }
        }
    }

    private func historyGroup(_ title: LocalizedStringKey, entries: [ClipboardHistoryEntry]) -> some View {
        VStack(alignment: .leading, spacing: 9) {
            Text(title).font(.system(size: 11, weight: .medium))
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).accessibilityAddTraits(.isHeader)
                .skeinLinkHeadingInset()
            LazyVStack(spacing: 0) {
                ForEach(Array(entries.enumerated()), id: \.element.id) { index, entry in
                    if index > 0 { Divider().opacity(0.2) }
                    ClipboardHistoryRow(
                        entry: entry,
                        preview: store.preview(for: entry),
                        onCopy: { onCopy(entry) },
                        onPin: { store.togglePin(entry) },
                        sourceDeviceName: entry.source == .remote ? remoteDeviceName : localDeviceName
                    )
                }
            }
            .skeinLinkRowSurface(cornerRadius: 14)
            .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
        }
    }

    private func uiString(_ key: String) -> String {
        String(localized: String.LocalizationValue(key), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }
}

struct ClipboardHistoryEmptyState: View {
    var symbol = "doc.on.clipboard"
    var title: LocalizedStringKey = "New entries will appear here"
    var detail: LocalizedStringKey = "Pin important entries to keep them when clearing."

    var body: some View {
        VStack(spacing: 0) {
            Image(systemName: symbol).font(.system(size: 30)).frame(width: 32, height: 32)
                .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).padding(.bottom, 15)
            Text(title).font(.system(size: 16, weight: .semibold)).padding(.bottom, 9)
            Text(detail).font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                .lineSpacing(4).fixedSize(horizontal: false, vertical: true)
        }
        .multilineTextAlignment(.center)
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .padding(.horizontal, 10).padding(.vertical, 35)
        .frame(maxWidth: .infinity)
    }
}

struct ClipboardFeedbackToast: View {
    let text: String
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        HStack(spacing: 9) {
            Image(systemName: "checkmark").font(.system(size: 14)).frame(width: 17, height: 17)
            Text(text).font(.system(size: 11)).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .padding(.vertical, 12).padding(.horizontal, 14)
        .background(SkeinLinkPalette.backdropMiddle, in: RoundedRectangle(cornerRadius: 12))
        .overlay { RoundedRectangle(cornerRadius: 12).stroke(SkeinLinkPalette.surfaceStroke, lineWidth: 1) }
        .shadow(color: (colorScheme == .light ? SkeinLinkPalette.onSurface : SkeinLinkPalette.primaryActionLabel).opacity(0.313725), radius: 10, y: 2)
        .accessibilityElement(children: .combine)
        .allowsHitTesting(false)
    }
}

private struct ClipboardHistoryRow: View {
    var entry: ClipboardHistoryEntry
    var preview: NSImage?
    var onCopy: () -> Void
    var onPin: () -> Void
    var sourceDeviceName: String
    @Environment(\.locale) private var locale
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var isExpanded = false
    @State private var isCodeHovered = false
    @State private var hovering = false

    private var canExpand: Bool {
        !entry.isImage && entry.isOneTimeCode != true && (entry.text.count > 80 || entry.text.contains("\n"))
    }

    var body: some View {
        HStack(alignment: isExpanded ? .top : .center, spacing: 11) {
            Button(action: onCopy) {
                HStack(spacing: 11) {
                    if entry.isImage {
                        if let image = preview {
                            Image(nsImage: image).resizable().interpolation(.high).scaledToFill()
                                .frame(width: 36, height: 36)
                                .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                        } else {
                            Image(systemName: "photo").font(.system(size: 22)).frame(width: 36, height: 36)
                        }
                    }
                    VStack(alignment: .leading, spacing: 4) {
                        Text(entry.isImage ? uiString("Image") : entry.displayText(revealed: isCodeHovered))
                            .font(.system(size: 12, weight: .medium))
                            .lineLimit(isExpanded ? nil : 1).truncationMode(.tail)
                            .fixedSize(horizontal: false, vertical: true)
                            .onHover { isCodeHovered = $0 }
                        Text(metadata).font(.system(size: 10))
                            .foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).lineLimit(1)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(maxWidth: .infinity, minHeight: 32, alignment: .leading)
                .contentShape(Rectangle())
            }
            .buttonStyle(RedesignButtonStyle(cornerRadius: 0, hoverOpacity: 0, pressedOpacity: 0))
            .accessibilityLabel(entry.isImage ? uiString("Image") : entry.isOneTimeCode == true && !isCodeHovered ? uiString("Verification code hidden") : entry.text)
            .accessibilityHint(Text("Click an entry to copy it again."))

            HStack(spacing: 4) {
                if canExpand {
                    Button {
                        withAnimation(reduceMotion ? nil : RedesignMotion.panel) { isExpanded.toggle() }
                    } label: {
                        Image(systemName: isExpanded ? "chevron.up" : "chevron.down")
                            .font(.system(size: 12)).frame(width: 30, height: 30)
                    }
                    .buttonStyle(RedesignButtonStyle(cornerRadius: 8))
                    .help(isExpanded ? uiString("Collapse") : uiString("Show full text"))
                    .accessibilityLabel(Text(isExpanded ? "Collapse" : "Show full text"))
                }
                Button(action: onPin) {
                    Image(systemName: entry.isPinned ? "pin.fill" : "pin")
                        .font(.system(size: 14)).frame(width: 34, height: 34)
                        .background(SkeinLinkPalette.onSurface.opacity(0.105), in: RoundedRectangle(cornerRadius: 9))
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                .help(entry.isPinned ? uiString("Unpin entry") : uiString("Pin entry"))
                .accessibilityLabel(Text(entry.isPinned ? "Unpin entry" : "Pin entry"))
                .accessibilityValue(Text(entry.isPinned ? "Pinned" : "Recent clipboard entries"))
            }
            .fixedSize(horizontal: true, vertical: false).layoutPriority(2)
        }
        .padding(13).frame(maxWidth: .infinity, minHeight: 58)
        .foregroundStyle(SkeinLinkPalette.onSurface)
        .background {
            Rectangle().fill(SkeinLinkPalette.onSurface.opacity(hovering ? 0.06 : 0))
        }
        .onHover { hovering = $0 }
        .animation(reduceMotion ? nil : RedesignMotion.hover, value: hovering)
    }

    private var metadata: String {
        let kind = uiString(entry.contentKind.rawValue)
        let source = String(format: uiString("Clipboard from device %@"), sourceDeviceName)
        let formatter = RelativeDateTimeFormatter()
        formatter.locale = locale
        formatter.unitsStyle = .short
        let now = Date()
        let copiedAt = Date(timeIntervalSince1970: Double(entry.timestamp) / 1000)
        let time = now.timeIntervalSince(copiedAt) < 60
            ? uiString("Recently")
            : formatter.localizedString(for: copiedAt, relativeTo: now)
        return "\(kind) · \(source) · \(time)"
    }

    private func uiString(_ key: String) -> String {
        String(localized: String.LocalizationValue(key), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }
}
