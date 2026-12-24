// Draws the moments of animations.html and writes one GIF for each film. It uses only what macOS has: swift animations.swift [folder for single pictures]
import AppKit
import ImageIO
import UniformTypeIdentifiers
import WebKit

struct Film: Decodable { let name: String; let times: [Double] }

@MainActor final class Drawer: NSObject, WKNavigationDelegate {
    let view = WKWebView(frame: NSRect(x: 0, y: 0, width: 960, height: 500))
    let folder = URL(fileURLWithPath: #filePath).deletingLastPathComponent()

    func start() {
        view.navigationDelegate = self
        view.loadFileURL(folder.appendingPathComponent("animations.html"), allowingReadAccessTo: folder)
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        Task {
            do { try await draw(); exit(0) } catch { print(error); exit(1) }
        }
    }

    func draw() async throws {
        let text = try await view.evaluateJavaScript("names()") as! String
        for film in try JSONDecoder().decode([Film].self, from: Data(text.utf8)) {
            let file = folder.appendingPathComponent(film.name + ".gif")
            let target = CGImageDestinationCreateWithURL(file as CFURL, UTType.gif.identifier as CFString, film.times.count, nil)!
            CGImageDestinationSetProperties(target, [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFLoopCount: 0]] as CFDictionary)
            for (index, time) in film.times.enumerated() {
                _ = try await view.evaluateJavaScript("show('\(film.name)', \(index))")
                try await Task.sleep(for: .milliseconds(150))
                let picture = try await view.takeSnapshot(configuration: nil)
                let bits = CGContext(data: nil, width: 1440, height: 750, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                     bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
                bits.interpolationQuality = .high
                bits.draw(picture.cgImage(forProposedRect: nil, context: nil, hints: nil)!, in: CGRect(x: 0, y: 0, width: 1440, height: 750))
                let image = bits.makeImage()!
                CGImageDestinationAddImage(target, image, [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFDelayTime: time / 100, kCGImagePropertyGIFUnclampedDelayTime: time / 100]] as CFDictionary)
                if CommandLine.arguments.count > 1 {
                    let single = URL(fileURLWithPath: CommandLine.arguments[1]).appendingPathComponent("\(film.name)-\(index).png")
                    let png = CGImageDestinationCreateWithURL(single as CFURL, UTType.png.identifier as CFString, 1, nil)!
                    CGImageDestinationAddImage(png, image, nil)
                    CGImageDestinationFinalize(png)
                }
            }
            guard CGImageDestinationFinalize(target) else { throw CocoaError(.fileWriteUnknown) }
        }
    }
}

MainActor.assumeIsolated {
    NSApplication.shared.setActivationPolicy(.prohibited)
    let drawer = Drawer()
    drawer.start()
    withExtendedLifetime(drawer) { NSApplication.shared.run() }
}
