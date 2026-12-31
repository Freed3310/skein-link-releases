import XCTest
import SwiftUI
@testable import SkeinLinkMac

final class PillNavMotionTests: XCTestCase {
    func testAllIconsRestOutsidePlaybackIncludingInvalidTime() {
        for destination in PillNavDestination.allCases {
            for time in [-1, 0, PillNavMotion.duration, 1_000, .infinity, -.infinity, .nan] {
                XCTAssertEqual(PillNavMotion.sample(destination, elapsed: time), PillNavMotion())
            }
        }
    }

    func testEveryFrameIsFiniteBoundedAndSettlesBeforeStop() {
        for destination in PillNavDestination.allCases {
            for frame in 0...780 {
                let pose = PillNavMotion.sample(destination, elapsed: Double(frame) / 1_000)
                let values = [pose.scaleX, pose.scaleY, pose.offsetY, pose.lipOffset, pose.lipScale]
                    + pose.dotOffsets + [CGFloat(pose.rotation)]
                XCTAssertTrue(values.allSatisfy(\.isFinite))
                XCTAssertTrue((0.83...1.12).contains(pose.scaleX))
                XCTAssertTrue((0.83...1.12).contains(pose.scaleY))
                XCTAssertLessThanOrEqual(abs(pose.offsetY), 4)
                XCTAssertLessThanOrEqual(abs(pose.rotation), 10)
                XCTAssertTrue(pose.dotOffsets.allSatisfy { abs($0) <= 3 })
            }
            XCTAssertEqual(PillNavMotion.sample(destination, elapsed: 0.75), PillNavMotion())
        }
    }

    func testDotsHaveSeparateDelayedPlayback() {
        let first = PillNavMotion.sample(.more, elapsed: 0.08)
        XCTAssertLessThan(first.dotOffsets[0], 0)
        XCTAssertEqual(first.dotOffsets[1], 0)
        XCTAssertEqual(first.dotOffsets[2], 0)
        let later = PillNavMotion.sample(.more, elapsed: 0.42)
        XCTAssertEqual(later.dotOffsets[0], 0)
        XCTAssertNotEqual(later.dotOffsets[2], 0)
    }

    @MainActor func testRestingGlyphsArePixelIdenticalToNativeSymbols() throws {
        for destination in PillNavDestination.allCases {
            let native = Image(systemName: destination.symbol)
                .font(.system(size: 15, weight: .medium)).frame(width: 17, height: 17)
            let split = PillNavSymbol(destination: destination, pose: .init())
            XCTAssertTrue(try pixels(native) == pixels(split), "Resting symbol changed: \(destination)")
        }
    }

    @MainActor private func pixels<V: View>(_ view: V) throws -> [UInt8] {
        let renderer = ImageRenderer(content: view.foregroundStyle(.black).padding(5).background(.white))
        renderer.scale = 2
        let image = try XCTUnwrap(renderer.cgImage)
        var bytes = [UInt8](repeating: 0, count: image.width * image.height * 4)
        let context = try XCTUnwrap(CGContext(data: &bytes, width: image.width, height: image.height,
            bitsPerComponent: 8, bytesPerRow: image.width * 4, space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
        return bytes
    }
}
