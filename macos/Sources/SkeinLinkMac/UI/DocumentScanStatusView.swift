import AppKit
import SwiftUI

struct DocumentScanStatusView: View {
    @ObservedObject var store: DocumentScanStore
    var onCancel: () -> Void
    @Environment(\.locale) private var locale
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        Group {
            if store.phase != .idle {
                VStack(alignment: .leading, spacing: 10) {
                    HStack(alignment: .top, spacing: 10) {
                        Image(systemName: store.phase == .waiting ? "doc.viewfinder" : store.phase == .failed ? "exclamationmark.circle" : "doc.text")
                            .font(.system(size: 22)).frame(width: 22, height: 26)
                        VStack(alignment: .leading, spacing: 4) {
                            Text(heading).font(.system(size: 12, weight: .semibold))
                            if let url = store.fileURL, store.phase == .ready {
                                Text(url.lastPathComponent).lineLimit(2).truncationMode(.middle)
                                    .font(.system(size: 10)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            } else if store.phase == .waiting {
                                Text("Request lasts 10 minutes").font(.system(size: 10)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                            }
                        }.frame(maxWidth: .infinity, alignment: .leading)
                        Button(action: store.isActive ? onCancel : store.reset) {
                            Image(systemName: "xmark").font(.system(size: 13)).frame(width: 32, height: 32)
                        }
                        .buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        .accessibilityLabel(Text(store.isActive ? "Cancel scanning" : "Dismiss PDF card"))
                        .accessibilityIdentifier(store.isActive ? "document-scan-cancel" : "document-scan-dismiss")
                    }
                    if store.phase == .waiting {
                        Text("The completed PDF will appear here.").font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74))
                        HomeTaskProgress(waiting: true, value: 0)
                    } else if store.phase == .receiving {
                        Text(status).font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.onSurface.opacity(0.74)).fixedSize(horizontal: false, vertical: true)
                        HomeTaskProgress(waiting: false, value: store.progress)
                    } else if store.phase == .failed {
                        Text(status).font(.system(size: 11)).foregroundStyle(SkeinLinkPalette.dangerInk).fixedSize(horizontal: false, vertical: true)
                    }
                    if let url = store.fileURL, store.phase == .ready {
                        HStack(spacing: 8) {
                            Button { NSWorkspace.shared.open(url) } label: {
                                Text("Open PDF").font(.system(size: 11, weight: .semibold))
                                    .padding(.horizontal, 10).frame(minHeight: 34)
                                    .background(SkeinLinkPalette.primaryActionFill, in: RoundedRectangle(cornerRadius: 9))
                                    .foregroundStyle(SkeinLinkPalette.primaryActionLabel)
                            }.buttonStyle(RedesignButtonStyle(cornerRadius: 9, primary: true))
                            Button { NSWorkspace.shared.activateFileViewerSelecting([url]) } label: {
                                Text("Show in Finder").font(.system(size: 11)).padding(.horizontal, 10).frame(minHeight: 34)
                                    .background(SkeinLinkPalette.onSurface.opacity(0.105), in: RoundedRectangle(cornerRadius: 9))
                            }.buttonStyle(RedesignButtonStyle(cornerRadius: 9))
                        }
                    }
                }
                .foregroundStyle(SkeinLinkPalette.onSurface)
                .padding(12).frame(maxWidth: .infinity, alignment: .leading)
                .skeinLinkRowSurface(cornerRadius: 15)
                .transition(reduceMotion ? .opacity : .opacity.combined(with: .offset(y: 5)))
            }
        }
        .animation(reduceMotion ? nil : RedesignMotion.page, value: store.phase)
        .accessibilityIdentifier("document-scan-status")
    }

    private var heading: LocalizedStringKey {
        switch store.phase {
        case .waiting: "Scanning on your Android"
        case .receiving: "Receiving PDF…"
        case .ready: "PDF ready"
        case .failed: "Could not receive the PDF"
        case .idle: ""
        }
    }

    private var status: String {
        switch store.phase {
        case .idle: ""
        case .waiting: String(localized: "Open Skein Link on your Android and scan the document. The request lasts 10 minutes.", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        case .receiving: String(localized: "Receiving PDF… If the connection drops, the transfer will resume.", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        case .ready: String(localized: "PDF received", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        case .failed: store.error ?? String(localized: "Android returned an invalid PDF.", bundle: SkeinLinkUILocalization.bundle(for: locale), locale: locale)
        }
    }
}

struct HomeTaskProgress: View {
    var waiting: Bool
    var value: Double
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    var body: some View {
        GeometryReader { geometry in
            ZStack(alignment: .leading) {
                Capsule().fill(SkeinLinkPalette.onSurface.opacity(0.105))
                if waiting && !reduceMotion {
                    TimelineView(.animation(minimumInterval: 1.0 / 30.0)) { timeline in
                        let t = timeline.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 2.4) / 2.4
                        Capsule().fill(LinearGradient(colors: [SkeinLinkBrand.gradientStart, SkeinLinkBrand.gradientEnd], startPoint: .leading, endPoint: .trailing))
                            .frame(width: geometry.size.width * 0.3)
                            .offset(x: geometry.size.width * (-0.33 + 1.66 * (0.5 - cos(t * .pi) * 0.5)))
                    }
                } else {
                    Capsule().fill(LinearGradient(colors: [SkeinLinkBrand.gradientStart, SkeinLinkBrand.gradientEnd], startPoint: .leading, endPoint: .trailing))
                        .frame(width: geometry.size.width * (waiting ? 0.3 : min(1, max(0, value))))
                        .animation(reduceMotion ? nil : .easeInOut(duration: 0.3), value: value)
                }
            }.clipShape(Capsule())
        }.frame(height: 3)
        .accessibilityLabel(Text(waiting ? "Waiting for Android" : "PDF progress"))
        .accessibilityValue(Text(waiting ? "" : "\(Int(min(1, max(0, value)) * 100))%"))
    }
}
