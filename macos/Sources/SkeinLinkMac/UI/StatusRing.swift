import SwiftUI

enum ConnectionRingState: Equatable {
    case connected
    case connecting
    case disconnected
}

private let lowBatteryThreshold = 20
private let lowBatteryColor = Color(red: 0xF5 / 255, green: 0x9E / 255, blue: 0x0B / 255)
private let connectingRotationDuration: TimeInterval = 1.1

struct StatusRing: View {
    var connectionState: ConnectionRingState
    var batteryLevel: Int?
    var diameter: CGFloat = 96
    var lineWidth: CGFloat = 8

    var body: some View {
        ZStack {
            switch connectionState {
            case .connected:
                connectedRing.transition(.opacity)
            case .connecting:
                connectingRing.transition(.opacity)
            case .disconnected:
                disconnectedRing.transition(.opacity)
            }
        }
        .frame(width: diameter, height: diameter)
        .animation(.easeInOut(duration: 0.28), value: connectionState)
        .animation(.easeInOut(duration: 0.6), value: batteryLevel)
    }

    private var connectedRing: some View {
        let fraction = batteryLevel.map { min(max(Double($0), 0), 100) / 100 } ?? 1
        let isLow = (batteryLevel ?? 100) < lowBatteryThreshold
        return ZStack {
            Circle().stroke(Color(nsColor: .separatorColor), lineWidth: lineWidth)
            Circle()
                .trim(from: 0, to: fraction)
                .stroke(
                    isLow ? AnyShapeStyle(lowBatteryColor) : AnyShapeStyle(SkeinLinkBrand.gradient),
                    style: StrokeStyle(lineWidth: lineWidth, lineCap: .round)
                )
                .rotationEffect(.degrees(-90))
        }
    }

    private var connectingRing: some View {
        TimelineView(.animation) { context in
            let elapsed = context.date.timeIntervalSinceReferenceDate
            let phase = elapsed.truncatingRemainder(dividingBy: connectingRotationDuration)
            let rotation = phase / connectingRotationDuration * 360
            ZStack {
                Circle().stroke(Color(nsColor: .separatorColor), lineWidth: lineWidth)
                Circle()
                    .trim(from: 0, to: 0.25)
                    .stroke(Color.secondary, style: StrokeStyle(lineWidth: lineWidth, lineCap: .round))
                    .rotationEffect(.degrees(rotation))
            }
        }
    }

    private var disconnectedRing: some View {
        Circle()
            .trim(from: 0, to: 0.89)
            .stroke(Color.secondary, style: StrokeStyle(lineWidth: lineWidth, lineCap: .round))
            .rotationEffect(.degrees(-90 + (360 * 0.11 / 2)))
    }
}
