import SwiftUI

struct PillNavIcon: View {
    let destination: PillNavDestination
    let isSelected: Bool
    let reduceMotion: Bool
    @State private var startedAt: Date?

    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 60, paused: startedAt == nil)) { context in
            let elapsed = startedAt.map { context.date.timeIntervalSince($0) } ?? -1
            PillNavSymbol(destination: destination, pose: PillNavMotion.sample(
                destination, elapsed: isSelected && !reduceMotion ? elapsed : -1
            ))
        }
        .frame(width: 17, height: 17)
        .allowsHitTesting(false)
        .accessibilityHidden(true)
        .transaction { $0.animation = nil }
        .onChange(of: isSelected) { selected in
            startedAt = selected && !reduceMotion ? Date() : nil
        }
        .onChange(of: reduceMotion) { reduced in
            if reduced { startedAt = nil }
        }
        .onDisappear { startedAt = nil }
        .task(id: startedAt) {
            guard let playback = startedAt else { return }
            do { try await Task.sleep(nanoseconds: 780_000_000) }
            catch { return }
            guard !Task.isCancelled, startedAt == playback else { return }
            startedAt = nil
        }
    }

}

struct PillNavSymbol: View {
    let destination: PillNavDestination
    let pose: PillNavMotion

    private var symbol: some View {
        Image(systemName: destination.symbol)
            .font(.system(size: 15, weight: .medium))
            .frame(width: 17, height: 17)
    }

    @ViewBuilder var body: some View {
        if pose == PillNavMotion() {
            symbol
        } else {
            animatedSymbol
        }
    }

    @ViewBuilder private var animatedSymbol: some View {
        switch destination {
        case .fileBrowser:
            ZStack {
                symbol.mask(FolderLipMask(inverted: true))
                symbol.mask(FolderLipMask(inverted: false))
                    .scaleEffect(x: pose.lipScale, y: 1)
                    .offset(y: pose.lipOffset)
            }
        case .more:
            ZStack {
                ForEach(0..<3) { index in
                    symbol.mask {
                        HStack(spacing: 0) {
                            Color.clear.frame(width: 17 * CGFloat(index) / 3)
                            Rectangle().frame(width: 17 / 3)
                            Spacer(minLength: 0)
                        }
                    }
                    .offset(y: pose.dotOffsets[index])
                }
            }
        default:
            symbol
                .scaleEffect(x: pose.scaleX, y: pose.scaleY)
                .rotationEffect(.degrees(pose.rotation))
                .offset(y: pose.offsetY)
        }
    }
}

private struct FolderLipMask: Shape {
    let inverted: Bool

    func path(in rect: CGRect) -> Path {
        let lip = CGRect(x: rect.width * 0.12, y: rect.height * 0.30,
                         width: rect.width * 0.76, height: rect.height * 0.15)
        return Path { path in
            if inverted {
                path.addRect(CGRect(x: 0, y: 0, width: rect.width, height: lip.minY))
                path.addRect(CGRect(x: 0, y: lip.maxY, width: rect.width, height: rect.height - lip.maxY))
                path.addRect(CGRect(x: 0, y: lip.minY, width: lip.minX, height: lip.height))
                path.addRect(CGRect(x: lip.maxX, y: lip.minY, width: rect.width - lip.maxX, height: lip.height))
            } else {
                path.addRect(lip)
            }
        }
    }
}

struct PillNavMotion: Equatable {
    static let duration: Double = 0.78
    var scaleX: CGFloat = 1
    var scaleY: CGFloat = 1
    var offsetY: CGFloat = 0
    var rotation: Double = 0
    var lipOffset: CGFloat = 0
    var lipScale: CGFloat = 1
    var dotOffsets: [CGFloat] = [0, 0, 0]

    static func sample(_ destination: PillNavDestination, elapsed: Double) -> Self {
        guard elapsed.isFinite, elapsed > 0, elapsed < duration else { return Self() }
        func curve(_ frames: [(Double, Double)], at time: Double? = nil) -> Double {
            let time = time ?? elapsed
            guard let first = frames.first, time > first.0 else { return frames.first?.1 ?? 0 }
            for (left, right) in zip(frames, frames.dropFirst()) where time <= right.0 {
                let fraction = (time - left.0) / (right.0 - left.0)
                return left.1 + (right.1 - left.1) * (1 - cos(.pi * fraction)) / 2
            }
            return frames.last?.1 ?? 0
        }
        var pose = Self()
        switch destination {
        case .home:
            pose.offsetY = curve([(0, 0), (0.08, 1), (0.23, -10.0 / 3), (0.42, 2.0 / 3), (0.59, -1.0 / 3), (0.74, 0)])
            pose.scaleX = curve([(0, 1), (0.08, 1.12), (0.23, 0.96), (0.42, 1.04), (0.74, 1)])
            pose.scaleY = curve([(0, 1), (0.08, 0.83), (0.23, 1.08), (0.42, 0.96), (0.74, 1)])
        case .clipboard:
            pose.offsetY = curve([(0, 0), (0.17, -11.0 / 3), (0.35, 0.5), (0.50, -2.0 / 3), (0.72, 0)])
            pose.rotation = curve([(0, 0), (0.15, 8), (0.34, -4), (0.51, 1.5), (0.72, 0)])
        case .fileBrowser:
            pose.lipOffset = curve([(0, 0), (0.18, 2), (0.35, -2.0 / 3), (0.53, 1.0 / 3), (0.72, 0)])
            pose.lipScale = curve([(0, 1), (0.18, 1.06), (0.35, 0.98), (0.72, 1)])
        case .photos:
            pose.rotation = curve([(0, 0), (0.16, -10), (0.34, 6), (0.51, -2), (0.72, 0)])
            let scale = curve([(0, 1), (0.12, 0.90), (0.30, 1.09), (0.49, 0.98), (0.72, 1)])
            pose.scaleX = scale
            pose.scaleY = scale
        case .more:
            pose.dotOffsets = (0..<3).map { index -> CGFloat in
                CGFloat(curve([(0, 0), (0.13, -3), (0.28, 0.5), (0.40, 0)], at: elapsed - Double(index) * 0.085))
            }
        }
        return pose
    }
}
