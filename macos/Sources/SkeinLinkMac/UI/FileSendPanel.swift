import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct FileSendPanel: View {
    @ObservedObject var server: SkeinLinkServer
    var onSent: () -> Void
    @State private var selection: [URL] = []
    @State private var showingImporter = false
    @State private var dropTargeted = false
    @State private var selectionError: String?
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Environment(\.locale) private var locale
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(String(format: localized("To %@ – directly from your Mac."), server.androidDeviceName))
                .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).lineSpacing(4).skeinLinkHeadingInset()
            VStack(spacing: 0) {
                Image(systemName: "paperplane").font(.system(size: 25))
                    .frame(width: 46, height: 46).skeinLinkRowSurface(cornerRadius: 14)
                    .padding(.bottom, 14)
                Text("Drag files here").font(.system(size: 16, weight: .semibold))
                    .multilineTextAlignment(.center)
                Text("or choose them on this Mac").font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .padding(.top, 5).padding(.bottom, 14)
                Button { showingImporter = true } label: {
                    Text("Choose files").font(.system(size: 12))
                        .padding(.horizontal, 17).frame(minHeight: 37)
                        .skeinLinkRowSurface(cornerRadius: 10)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 10)).disabled(!server.isPaired)
            }
            .padding(.horizontal, 18).padding(.vertical, 22)
            .frame(maxWidth: .infinity, minHeight: 205)
            .background(LinearGradient(colors: [SkeinLinkBrand.gradientStart.opacity(dropTargeted ? 0.086275 : 0.023529), SkeinLinkBrand.gradientEnd.opacity(dropTargeted ? 0.090196 : 0.035294)], startPoint: .topLeading, endPoint: .bottomTrailing), in: RoundedRectangle(cornerRadius: 17))
            .overlay {
                RoundedRectangle(cornerRadius: 17)
                    .stroke(dropTargeted ? (colorScheme == .dark ? SkeinLinkBrand.gradientStart : SkeinLinkPalette.brandInk) : SkeinLinkPalette.onSurface.opacity(colorScheme == .dark ? 0.270588 : 0.25098),
                            style: StrokeStyle(lineWidth: 1, dash: [5, 4]))
                if dropTargeted {
                    RoundedRectangle(cornerRadius: 17).inset(by: 1).stroke(SkeinLinkBrand.gradientStart.opacity(0.207843), lineWidth: 1)
                }
            }
            .onDrop(of: [UTType.fileURL.identifier], isTargeted: $dropTargeted) { providers in
                guard server.isPaired else { return false }
                for provider in providers where provider.hasItemConformingToTypeIdentifier(UTType.fileURL.identifier) {
                    provider.loadItem(forTypeIdentifier: UTType.fileURL.identifier, options: nil) { item, error in
                        let url = (item as? Data).flatMap { URL(dataRepresentation: $0, relativeTo: nil) } ?? item as? URL
                        Task { @MainActor in
                            if let url { add([url]) }
                            else if let error { selectionError = error.localizedDescription }
                        }
                    }
                }
                return true
            }
            Text("Documents, photos and other files").font(.system(size: 10)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
            if !server.hasActiveLanConnection {
                Text("Files will be sent when a connection is available.")
                    .font(.system(size: 12)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                    .fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
            }
            if !selection.isEmpty {
                VStack(spacing: 0) {
                    ForEach(selection, id: \.self) { url in
                        HStack(spacing: 10) {
                            Image(systemName: "doc")
                            VStack(alignment: .leading, spacing: 3) {
                                Text(url.lastPathComponent).font(.system(size: 12, weight: .medium))
                                    .lineLimit(1).truncationMode(.middle)
                                Text(fileSize(url)).font(.system(size: 10)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            }
                            Spacer(minLength: 0)
                            Button { selection.removeAll { $0 == url } } label: {
                                Image(systemName: "xmark").frame(width: 30, height: 30)
                            }
                            .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                            .accessibilityLabel(Text("Remove \(url.lastPathComponent)"))
                        }
                        .padding(12)
                        if url != selection.last { Divider().opacity(0.2) }
                    }
                }.skeinLinkRowSurface(cornerRadius: 14)
            }
            if let selectionError {
                Text(selectionError).font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.dangerInk)
                    .fixedSize(horizontal: false, vertical: true).skeinLinkHeadingInset()
            }
            HStack(spacing: 12) {
                Text(selection.isEmpty ? localized("No files selected") :
                        String(format: localized("%lld files selected"), Int64(selection.count)) + " · " + totalSize)
                    .font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).skeinLinkHeadingInset()
                Spacer(minLength: 0)
                Button {
                    server.sendFiles(selection)
                    onSent()
                } label: {
                    Text("Send").font(.system(size: 12, weight: .semibold))
                        .frame(minWidth: 113, minHeight: 41)
                        .background(SkeinLinkPalette.primaryActionFill, in: RoundedRectangle(cornerRadius: 11))
                        .foregroundStyle(SkeinLinkPalette.primaryActionLabel)
                }
                .buttonStyle(RedesignButtonStyle(cornerRadius: 11, primary: true))
                .disabled(selection.isEmpty || !server.isPaired)
            }
        }
        .fileImporter(isPresented: $showingImporter, allowedContentTypes: [.item], allowsMultipleSelection: true) { result in
            switch result {
            case .success(let urls): add(urls)
            case .failure(let error): selectionError = error.localizedDescription
            }
        }
        .animation(reduceMotion ? nil : .easeOut(duration: 0.18), value: dropTargeted)
    }

    private func localized(_ key: String) -> String {
        String(localized: String.LocalizationValue(key), bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
    }

    private var totalSize: String {
        let bytes = selection.reduce(Int64(0)) { total, url in
            let accessed = url.startAccessingSecurityScopedResource()
            defer { if accessed { url.stopAccessingSecurityScopedResource() } }
            return total + Int64((try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 0)
        }
        return ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
    }

    private func add(_ urls: [URL]) {
        for url in urls where !selection.contains(url) { selection.append(url) }
    }

    private func fileSize(_ url: URL) -> String {
        let accessed = url.startAccessingSecurityScopedResource()
        defer { if accessed { url.stopAccessingSecurityScopedResource() } }
        guard let bytes = try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize else { return "" }
        return ByteCountFormatter.string(fromByteCount: Int64(bytes), countStyle: .file)
    }
}
