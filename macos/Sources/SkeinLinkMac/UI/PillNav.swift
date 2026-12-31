import SwiftUI

enum PillNavDestination: CaseIterable {
    case home
    case clipboard
    case fileBrowser
    case photos
    case more

    var symbol: String {
        switch self {
        case .home: return "house"
        case .clipboard: return "doc.on.clipboard"
        case .fileBrowser: return "folder"
        case .photos: return "photo.on.rectangle.angled"
        case .more: return "ellipsis"
        }
    }

    var title: LocalizedStringKey {
        switch self {
        case .home: "Home"
        case .clipboard: "Clipboard"
        case .fileBrowser: "Files"
        case .photos: "Photos"
        case .more: "More"
        }
    }
}

struct PillNav: View {
    var selected: PillNavDestination
    var onSelect: (PillNavDestination) -> Void
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @Namespace private var selectionNamespace

    var body: some View {
        HStack(spacing: 2) {
            ForEach(PillNavDestination.allCases, id: \.self) { destination in
                pillButton(destination)
            }
        }
        .padding(4)
        .frame(width: 360, height: 48)
        .skeinLinkGlassSurface(cornerRadius: 24)
        .overlay(Capsule().stroke(SkeinLinkPalette.glassBorder, lineWidth: 1))
        .padding(.bottom, 12)
        .padding(.top, 8)
        .animation(reduceMotion ? nil : .easeOut(duration: 0.24), value: selected)
    }

    private func pillButton(_ destination: PillNavDestination) -> some View {
        let isSelected = destination == selected
        return Button {
            onSelect(destination)
        } label: {
            VStack(spacing: 3) {
                PillNavIcon(destination: destination, isSelected: isSelected, reduceMotion: reduceMotion)
                Text(destination.title).font(.system(size: 9.5))
            }
                .frame(maxWidth: .infinity, minHeight: 38)
                .contentShape(Capsule())
                .background {
                    if isSelected {
                        Capsule().fill(SkeinLinkPalette.onSurface.opacity(0.075))
                            .matchedGeometryEffect(id: "selection", in: selectionNamespace)
                    }
                }
        }
        .buttonStyle(RedesignButtonStyle(cornerRadius: 23))
        .accessibilityAddTraits(isSelected ? .isSelected : [])
        .foregroundStyle(
            isSelected ? SkeinLinkPalette.onSurface : SkeinLinkPalette.onSurface.opacity(0.6)
        )
    }
}

struct MessagesContactsIcon: Shape {
    func path(in rect: CGRect) -> Path {
        let sx = rect.width / 24, sy = rect.height / 24
        func point(_ x: CGFloat, _ y: CGFloat) -> CGPoint { CGPoint(x: x * sx, y: y * sy) }
        var path = Path()
        path.addEllipse(in: CGRect(x: 3.9 * sx, y: 3.8 * sy, width: 6.2 * sx, height: 6.2 * sy))
        path.move(to: point(2.5, 15.4))
        path.addCurve(to: point(11.5, 15.4), control1: point(2.5, 9.4), control2: point(11.5, 9.4))
        path.addRoundedRect(in: CGRect(x: 12.6 * sx, y: 12.3 * sy, width: 9.4 * sx, height: 7.3 * sy),
                            cornerSize: CGSize(width: 2 * sx, height: 2 * sy))
        path.move(to: point(15.6, 19.6)); path.addLine(to: point(15.6, 22.3)); path.addLine(to: point(18.7, 19.6))
        return path
    }
}
