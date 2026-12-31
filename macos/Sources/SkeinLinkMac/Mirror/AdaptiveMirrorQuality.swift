import Foundation

final class AdaptiveMirrorQuality: @unchecked Sendable {
    private let lock = NSLock()
    private let direction: String
    private let levels: [Int]
    private var level: Int
    private var sent: [Int64: Int64] = [:]
    private var order: [Int64] = []
    private var firstSentAt: Int64?
    private var lastFeedbackAt: Int64?
    private var lastAcknowledgedPts = Int64.min
    private var lastAdjustmentAt = Int64.min
    private var healthyReports = 0
    private var healthySince: Int64?
    private var minimumAge: Int64?
    private var smoothedAge: Double?

    static var nowMillis: Int64 { Int64(ProcessInfo.processInfo.systemUptime * 1_000) }

    init(direction: String, initialBitRate: Int, maximumBitRate: Int) {
        self.direction = direction
        levels = [250_000, 450_000, 700_000, 1_200_000, 2_500_000, 4_000_000, 6_000_000, 8_000_000]
            .filter { $0 <= maximumBitRate }
        precondition(!levels.isEmpty)
        level = levels.lastIndex(where: { $0 <= initialBitRate }) ?? 0
    }

    func recordSent(_ pts: Int64, now: Int64) {
        lock.withLock {
            if firstSentAt == nil { firstSentAt = now }
            if sent[pts] == nil { order.append(pts) }
            sent[pts] = now
            if order.count > 180 { sent.removeValue(forKey: order.removeFirst()) }
        }
    }

    @discardableResult
    func accept(_ feedback: MirrorFeedback, now: Int64) -> Bool {
        lock.withLock {
            guard feedback.direction == direction, feedback.presentationTimeUs > lastAcknowledgedPts,
                  (200...10_000).contains(feedback.intervalMillis),
                  (1...1_000).contains(feedback.receivedFrames),
                  (0...feedback.receivedFrames).contains(feedback.droppedFrames),
                  let sentAt = sent[feedback.presentationTimeUs], now >= sentAt else { return false }
            let age = now - sentAt
            lastAcknowledgedPts = feedback.presentationTimeUs
            lastFeedbackAt = now
            order.removeAll { pts in
                guard pts <= feedback.presentationTimeUs else { return false }
                sent.removeValue(forKey: pts)
                return true
            }
            minimumAge = min(minimumAge ?? age, age)
            let averageAge = (smoothedAge ?? Double(age)) * 0.8 + Double(age) * 0.2
            smoothedAge = averageAge
            let queuedMillis = max(0, Int64(averageAge - Double(minimumAge ?? 0)))
            let loss = Double(feedback.droppedFrames) / Double(feedback.receivedFrames)
            let excessAge = max(0, age - (minimumAge ?? age))
            if excessAge > 1_500 || queuedMillis > 600 || loss >= 0.08 {
                healthyReports = 0
                healthySince = nil
                if canAdjust(now, interval: 2_000) {
                    level = max(0, level - (excessAge > 2_500 || loss >= 0.3 ? 2 : 1))
                    lastAdjustmentAt = now
                }
            } else if queuedMillis < 450 && excessAge < 1_000 && loss < 0.02 {
                if healthySince == nil { healthySince = now }
                healthyReports += 1
                let stableMillis = now - (healthySince ?? now)
                if healthyReports >= 8 && stableMillis >= 7_000 && canAdjust(now, interval: 10_000) {
                    level = min(levels.count - 1, level + 1)
                    healthyReports = 0
                    healthySince = now
                    lastAdjustmentAt = now
                }
            } else {
                healthyReports = 0
                healthySince = nil
            }
            return true
        }
    }

    func bitRate(now: Int64) -> Int {
        lock.withLock {
            if let lastReport = lastFeedbackAt ?? firstSentAt,
               now - lastReport > 3_000, canAdjust(now, interval: 3_000) {
                level = max(0, level - 1)
                healthyReports = 0
                healthySince = nil
                lastAdjustmentAt = now
            }
            return levels[level]
        }
    }

    func congested(now: Int64) {
        lock.withLock {
            healthyReports = 0
            healthySince = nil
            if canAdjust(now, interval: 2_000) {
                level = max(0, level - 1)
                lastAdjustmentAt = now
            }
        }
    }

    private func canAdjust(_ now: Int64, interval: Int64) -> Bool {
        lastAdjustmentAt == .min || now - lastAdjustmentAt >= interval
    }
}
