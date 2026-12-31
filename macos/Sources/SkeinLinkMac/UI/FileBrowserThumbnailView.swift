import SwiftUI

struct FileBrowserThumbnailView: View {
    @ObservedObject var thumbnail: FileBrowserThumbnail
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    let symbol: String
    let symbolSize: CGFloat
    let tint: Color
    let cornerRadius: CGFloat

    var body: some View {
        GeometryReader { geometry in
            ZStack {
                if let image = thumbnail.image {
                    Image(nsImage: image).resizable().scaledToFill()
                        .frame(width: geometry.size.width, height: geometry.size.height)
                        .transition(.opacity)
                } else {
                    Image(systemName: symbol).font(.system(size: symbolSize))
                        .foregroundStyle(tint)
                        .transition(.opacity)
                }
            }
            .frame(width: geometry.size.width, height: geometry.size.height)
            .clipped()
            .clipShape(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous))
            .animation(reduceMotion ? nil : RedesignMotion.hover, value: thumbnail.image != nil)
        }
    }
}
