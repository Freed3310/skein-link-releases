import SwiftUI

enum SkeinLinkBrand {
    static let gradientStart = Color(red: 0x5E / 255, green: 0xEA / 255, blue: 0xD4 / 255)
    static let gradientEnd = Color(red: 0x81 / 255, green: 0x8C / 255, blue: 0xF8 / 255)
    static let gradient = LinearGradient(colors: [gradientStart, gradientEnd], startPoint: .topLeading, endPoint: .bottomTrailing)
}

struct BrandMark: View {
    var size: CGFloat = 28

    var body: some View {
        Image("ApprovedBrandMark")
            .resizable()
            .interpolation(.high)
            .scaledToFit()
            .frame(width: size, height: size)
            .accessibilityHidden(true)
    }
}
