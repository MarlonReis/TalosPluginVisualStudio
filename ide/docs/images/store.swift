// Makes the recordings of the store page from the pictures of store-pictures.yml.
//   swift store.swift <folder with frames> <output folder> [name]
// A picture is film-milliseconds-x-y.png, where x and y are the place of the pointer.
import AppKit
import ImageIO
import UniformTypeIdentifiers

struct Scene { let from: Int, to: Int, area: CGRect, text: String, hold: Int }
struct Movie { let name: String, film: String, width: CGFloat, scenes: [Scene] }

let shortest = 160, longest = 900, last = 2600
func part(_ x: CGFloat, _ y: CGFloat, _ width: CGFloat, _ height: CGFloat) -> CGRect { CGRect(x: x, y: y, width: width, height: height) }

let movies: [Movie] = try! {
    // store.json holds the scenes: the time in the film, the part of the screen, the sentence below it and the shortest time of a picture.
    let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("store.json")
    let list = try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as! [[String: Any]]
    return list.map { item in
        Movie(name: item["name"] as! String, film: item["film"] as! String, width: item["width"] as! CGFloat,
              scenes: (item["scenes"] as! [[String: Any]]).map { scene in
                  let area = scene["area"] as! [CGFloat]
                  return Scene(from: scene["from"] as! Int, to: scene["to"] as! Int, area: part(area[0], area[1], area[2], area[3]), text: scene["text"] as! String, hold: scene["hold"] as? Int ?? shortest)
              })
    }
}()

let bar: CGFloat = 46

func draw(_ image: CGImage, _ scene: Scene, _ pointer: CGPoint, _ width: CGFloat, _ height: CGFloat) -> CGImage {
    let context = CGContext(data: nil, width: Int(width), height: Int(height + bar), bitsPerComponent: 8, bytesPerRow: 0,
                            space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
    context.interpolationQuality = .high
    context.setFillColor(CGColor(red: 0.12, green: 0.12, blue: 0.12, alpha: 1))
    context.fill(CGRect(x: 0, y: 0, width: width, height: height + bar))
    let scale = min(width / scene.area.width, height / scene.area.height)
    let shown = CGSize(width: scene.area.width * scale, height: scene.area.height * scale)
    let left = (width - shown.width) / 2, bottom = bar + (height - shown.height) / 2
    context.draw(image.cropping(to: scene.area)!, in: CGRect(x: left, y: bottom, width: shown.width, height: shown.height))

    if scene.area.contains(pointer) {
        let x = left + (pointer.x - scene.area.minX) * scale, y = bottom + shown.height - (pointer.y - scene.area.minY) * scale
        let shape = CGMutablePath()
        shape.addLines(between: [(0, 0), (0, -21), (5, -16.5), (8.5, -24), (12, -22.5), (8.7, -15.3), (15, -15)].map { CGPoint(x: x + $0.0, y: y + $0.1) })
        shape.closeSubpath()
        context.setFillColor(.white); context.setStrokeColor(.black); context.setLineWidth(1.3)
        context.addPath(shape); context.drawPath(using: .fillStroke)
    }

    context.setFillColor(CGColor(red: 0.36, green: 0.18, blue: 0.57, alpha: 1))
    context.fill(CGRect(x: 0, y: 0, width: width, height: bar))
    NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: false)
    let text = NSAttributedString(string: scene.text, attributes: [.font: NSFont.systemFont(ofSize: 20, weight: .semibold), .foregroundColor: NSColor.white])
    precondition(text.size().width < width - 40, "Too long: \(scene.text)")
    text.draw(at: CGPoint(x: 20, y: (bar - text.size().height) / 2))
    return context.makeImage()!
}

let folder = CommandLine.arguments[1], output = CommandLine.arguments[2]
let only = CommandLine.arguments.count > 3 ? CommandLine.arguments[3] : nil
let files = try FileManager.default.contentsOfDirectory(atPath: folder)
for movie in movies where only == nil || only == movie.name {
    let pictures = files.filter { $0.hasPrefix(movie.film + "-") }.sorted().map { file -> (file: String, time: Int, pointer: CGPoint) in
        let parts = file.dropLast(4).split(separator: "-")
        return (file, Int(parts[1])!, CGPoint(x: Double(parts[2])!, y: Double(parts[3])!))
    }
    let height = (movie.width * movie.scenes[0].area.height / movie.scenes[0].area.width).rounded()
    var frames: [(image: CGImage, time: Int)] = []
    for (number, scene) in movie.scenes.enumerated() {
        var due = Int.min
        let chosen = pictures.enumerated().filter { $0.element.time >= scene.from && $0.element.time < scene.to }
        for (index, picture) in chosen {
            let isLast = index == chosen.last!.offset
            if picture.time < due && !isLast { continue }
            due = picture.time + shortest
            let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: folder + "/" + picture.file) as CFURL, nil)!
            let image = draw(CGImageSourceCreateImageAtIndex(source, 0, nil)!, scene, picture.pointer, movie.width, height)
            let next = index + 1 < pictures.count ? pictures[index + 1].time - picture.time : longest
            let time = isLast ? (number == movie.scenes.count - 1 ? last : 1500) : min(max(next, scene.hold), longest)
            if let previous = frames.last, previous.image.dataProvider!.data == image.dataProvider!.data { frames[frames.count - 1].time = min(previous.time + time, isLast ? last : longest) }
            else { frames.append((image, time)) }
        }
    }

    let path = output + "/" + movie.name + ".gif"
    let file = CGImageDestinationCreateWithURL(URL(fileURLWithPath: path) as CFURL, UTType.gif.identifier as CFString, frames.count, nil)!
    CGImageDestinationSetProperties(file, [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFLoopCount: 0]] as CFDictionary)
    for frame in frames {
        CGImageDestinationAddImage(file, frame.image, [kCGImagePropertyGIFDictionary: [kCGImagePropertyGIFUnclampedDelayTime: Double(frame.time) / 1000, kCGImagePropertyGIFDelayTime: Double(frame.time) / 1000]] as CFDictionary)
    }
    precondition(CGImageDestinationFinalize(file))
    let size = try FileManager.default.attributesOfItem(atPath: path)[.size] as! Int
    print("\(movie.name): \(frames.count) pictures, \(frames.map(\.time).reduce(0, +) / 1000) s, \(size / 1024) KB")
}
