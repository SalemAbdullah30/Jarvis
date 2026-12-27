import AVFoundation
import VideoToolbox
import XCTest
@testable import JARVIS

final class VideoTests: XCTestCase {
    /// As the server sends it: which camera, then three pictures of a test pattern (320x180) from the same encoder.
    private let sent = Data(base64Encoded: "AAAAAFAAAAAAAAAAAHsiY2FtZXJhIjoiaGVyZTpkZXNrIiwicm9sZSI6ImRlc2siLCJuYW1lIjoiTWljcm9zb2Z0IiwiZnVsbCI6bnVsbCwiaGVpZ2h0IjoxODB9AQAAA+cAAAAAAAAAAAAAAAEJEAAAAAFnTUAN2gUGfnwFqDAwNSgAAAMACAAAAwHkeKFVAAAAAWjvPIAAAAEGBf//ptxF6b3m2Ui3lizYINkj7u94MjY0IC0gY29yZSAxNjUgLSBILjI2NC9NUEVHLTQgQVZDIGNvZGVjIC0gQ29weWxlZnQgMjAwMy0yMDI1IC0gaHR0cDovL3d3dy52aWRlb2xhbi5vcmcveDI2NC5odG1sIC0gb3B0aW9uczogY2FiYWM9MSByZWY9MSBkZWJsb2NrPTE6MDowIGFuYWx5c2U9MHgxOjB4MSBtZT1kaWEgc3VibWU9MSBwc3k9MSBwc3lfcmQ9MS4wMDowLjAwIG1peGVkX3JlZj0wIG1lX3JhbmdlPTE2IGNocm9tYV9tZT0xIHRyZWxsaXM9MCA4eDhkY3Q9MCBjcW09MCBkZWFkem9uZT0yMSwxMSBmYXN0X3Bza2lwPTEgY2hyb21hX3FwX29mZnNldD0wIHRocmVhZHM9MiBsb29rYWhlYWRfdGhyZWFkcz0yIHNsaWNlZF90aHJlYWRzPTEgc2xpY2VzPTIgbnI9MCBkZWNpbWF0ZT0xIGludGVybGFjZWQ9MCBibHVyYXlfY29tcGF0PTAgY29uc3RyYWluZWRfaW50cmE9MCBiZnJhbWVzPTAgd2VpZ2h0cD0xIGtleWludD0zMCBrZXlpbnRfbWluPTMgc2NlbmVjdXQ9NDAgaW50cmFfcmVmcmVzaD0wIHJjX2xvb2thaGVhZD0wIHJjPWNiciBtYnRyZWU9MCBiaXRyYXRlPTEwMCByYXRldG9sPTEuMCBxY29tcD0wLjYwIHFwbWluPTAgcXBtYXg9NjkgcXBzdGVwPTQgdmJ2X21heHJhdGU9MTAwIHZidl9idWZzaXplPTYwIG5hbF9ocmQ9bm9uZSBmaWxsZXI9MCBpcF9yYXRpbz0xLjQwIGFxPTE6MS4wMACAAAABZYiECb/rOZYLvngNctNl96pWebMZEhhbwRVJPf9k1AAAtBrg9m5eo1nxQQEEAABOheasD0IFFEQAc6VWhPv2TZpJE+Pgu67dx7iviv7RT4KjSIH/6jfjxF35d1nIGXkxbuaT9ifRV/XLKuaqQXz+piF1y//uRnc6h+RpH5mx80Zfdhv7Av71v5E6a+EAAAFlA8iIQJv/6zmWC754DXLTZfeqVnmzGRIYW8DK0AD+fTVlNQ23ZtaJ/y8CE6em7sE+e2LaRcF+n2I4JQHO7edG3zTFGvL3VtPf4ry1ix26gpLqcb2/uYtC05UcggM0N/6taG/0qbnDbFimpynVgWm0wAeYAAAroeWKJQIAAABFAAAAAAAAAAAAAAABCTAAAAFBmiYj3/MgA0ePIEZ6QAwHhIcv1MazIuTjuFQAAAFBA8miYj3/8/Yl6fbx2ooEZ94XTAAN4fPjF1kFLtACAAAAbAAAAAAAAAAAAAAAAQkwAAABQZpGIVf//IQAsXoy+jOJXwSQBzURL77N/hnn1S6d5u41tjsW7ZrIgQgtyRhjvQAAAUEDyaRiFX/8tWRmenPAAdQhQP6BlKK9piyvmVOb8pudysjIaifocAe2ryeoRDe6ceYX")!

    func testPacketsArriveInAnyPieces() throws {
        for size in [1, 7, 100, 5000] {
            var buffer = Data()
            var all: [VideoPacket] = []
            var at = 0
            while at < sent.count { buffer.append(sent[at..<min(at + size, sent.count)]); at += size; all += try VideoPacket.take(from: &buffer) }
            XCTAssertEqual(all.map(\.kind), [0, 1, 2, 2], "pieces of \(size)")
            XCTAssertTrue(buffer.isEmpty)
        }
        var nonsense = Data(repeating: 9, count: 40)
        XCTAssertThrowsError(try VideoPacket.take(from: &nonsense))
    }

    /// Really decoded, not only wrapped: a picture comes out for each one that went in.
    func testThePicturesDecode() throws {
        var buffer = sent
        let pictures = try VideoPacket.take(from: &buffer).filter { $0.kind != 0 }
        var early = VideoUnpacker()
        XCTAssertNil(early.sample(pictures[1].body), "a change without the picture before it")
        var unpacker = VideoUnpacker()
        let samples = pictures.compactMap { unpacker.sample($0.body) }
        XCTAssertEqual(samples.count, 3)
        let format = try XCTUnwrap(unpacker.format)
        XCTAssertEqual(CMVideoFormatDescriptionGetDimensions(format).width, 320)
        var made: VTDecompressionSession?
        XCTAssertEqual(VTDecompressionSessionCreate(allocator: nil, formatDescription: format, decoderSpecification: nil, imageBufferAttributes: nil, outputCallback: nil, decompressionSessionOut: &made), noErr)
        let session = try XCTUnwrap(made)
        var decoded = 0
        for sample in samples {
            VTDecompressionSessionDecodeFrame(session, sampleBuffer: sample, flags: [], infoFlagsOut: nil) { status, _, image, _, _ in if status == noErr, image != nil { decoded += 1 } }
        }
        VTDecompressionSessionWaitForAsynchronousFrames(session)
        XCTAssertEqual(decoded, 3)
    }

    func testAnOfferToOpenACamera() throws {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        func state(_ video: String) throws -> PhoneState { try decoder.decode(PhoneState.self, from: Data((#"{"state":"ready","turn":1,"last":{"heard":"","reply":"","problem":null,"at":null},"video":"# + video + "}").utf8)) }
        XCTAssertEqual(try state(#"{"n":1798360000000,"camera":"here:desk","role":"desk","name":"Microsoft"}"#).video?.camera, "here:desk")
        XCTAssertNil(try state("null").video)
    }
}
