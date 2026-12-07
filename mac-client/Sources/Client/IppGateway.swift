import Foundation
import Network

final class IppGateway {
    private let listener: NWListener
    private let queue = DispatchQueue(label: "com.elevatesocial.printclient.ipp")
    private let apiURL: String
    private let token: String
    private let status: (String) -> Void

    init(apiURL: String, token: String, status: @escaping (String) -> Void) throws {
        self.apiURL = apiURL
        self.token = token
        self.status = status
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: .ipv4(.loopback), port: NWEndpoint.Port(rawValue: 9631)!)
        listener = try NWListener(using: parameters)
        listener.newConnectionHandler = { [weak self] connection in
            guard let self else { connection.cancel(); return }
            connection.start(queue: self.queue)
            self.receive(connection, state: HTTPState())
        }
    }

    func start() { listener.start(queue: queue) }
    func cancel() { listener.cancel() }

    private func receive(_ connection: NWConnection, state: HTTPState) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 64 * 1024) { [weak self] data, _, complete, error in
            guard let self else { connection.cancel(); return }
            if let data { state.bytes.append(data) }
            if error != nil { connection.cancel(); return }
            if let parsed = state.parseHeaderIfNeeded() {
                guard parsed.path == "/ipp/print", parsed.method == "POST", parsed.contentLength <= 31 * 1024 * 1024 else {
                    self.send(connection, statusCode: parsed.contentLength > 31 * 1024 * 1024 ? 413 : 404, contentType: "text/plain", body: Data("Invalid local print request".utf8)); return
                }
                if state.hasCompleteBody {
                    Task { await self.process(connection, state: state) }
                } else if !complete {
                    self.receive(connection, state: state)
                } else {
                    self.send(connection, statusCode: 400, contentType: "text/plain", body: Data("Incomplete print request".utf8))
                }
            } else if !complete {
                self.receive(connection, state: state)
            } else {
                self.send(connection, statusCode: 400, contentType: "text/plain", body: Data("Invalid HTTP request".utf8))
            }
        }
    }

    private func process(_ connection: NWConnection, state: HTTPState) async {
        guard let body = state.body else { send(connection, statusCode: 400, contentType: "text/plain", body: Data()); return }
        do {
            let request = try IPPRequest(data: body)
            let response: Data
            switch request.operation {
            case 0x000B: response = IPPResponse.printerAttributes(requestId: request.requestId)
            case 0x0004: response = IPPResponse.success(requestId: request.requestId)
            case 0x0002:
                let document = body.subdata(in: request.documentOffset..<body.count)
                guard !document.isEmpty else { throw IppFailure("Print job had no document data.") }
                guard document.count <= 30 * 1024 * 1024 else { throw IppFailure("Print job is larger than 30 MB.") }
                let format = request.text("document-format") ?? "application/postscript"
                let jobId = try await upload(document, format: format, request: request)
                status("Print job \(jobId) was queued.")
                response = IPPResponse.jobSuccess(requestId: request.requestId, jobId: 1)
            default: response = IPPResponse.error(requestId: request.requestId, status: 0x0501, message: "Unsupported IPP operation.")
            }
            send(connection, statusCode: 200, contentType: "application/ipp", body: response)
        } catch {
            status("Print job could not be queued: \(error.localizedDescription)")
            let response = (try? IPPRequest(data: body)).map { IPPResponse.error(requestId: $0.requestId, status: 0x0500, message: error.localizedDescription) } ?? Data()
            send(connection, statusCode: 200, contentType: "application/ipp", body: response)
        }
    }

    private func upload(_ document: Data, format: String, request: IPPRequest) async throws -> String {
        let extensionName: String
        let uploadFormat: String
        switch format.lowercased() {
        case "application/pdf":
            extensionName = "pdf"
            uploadFormat = "application/pdf"
        case "application/octet-stream" where document.starts(with: Data("%PDF-".utf8)):
            extensionName = "pdf"
            uploadFormat = "application/pdf"
        default: throw IppFailure("The Mac print queue sent an unsupported format: \(format).")
        }
        let boundary = "ElevatePrint-\(UUID().uuidString)"
        let options: [String: Any] = [
            "copies": min(50, max(1, request.integer("copies") ?? 1)),
            "color": request.text("print-color-mode") == "monochrome" ? "grayscale" : "color",
            "duplex": request.text("sides").map { $0 == "two-sided-long-edge" ? "long-edge" : ($0 == "two-sided-short-edge" ? "short-edge" : "simplex") } ?? "simplex",
            "paperSize": normalizeMedia(request.text("media") ?? "na-letter"),
            "inputTray": "auto",
            "orientation": request.integer("orientation-requested") == 4 ? "landscape" : "portrait",
            "pageRange": "",
            "collate": (request.text("multiple-document-handling") ?? "").contains("collated"),
        ]
        let optionData = try JSONSerialization.data(withJSONObject: options)
        let title = safeName(request.text("document-name") ?? "print-job")
        var payload = Data()
        payload.append(Data("--\(boundary)\r\nContent-Disposition: form-data; name=\"options\"\r\nContent-Type: application/json\r\n\r\n".utf8))
        payload.append(optionData)
        payload.append(Data("\r\n--\(boundary)\r\nContent-Disposition: form-data; name=\"file\"; filename=\"\(title).\(extensionName)\"\r\nContent-Type: \(uploadFormat)\r\n\r\n".utf8))
        payload.append(document)
        payload.append(Data("\r\n--\(boundary)--\r\n".utf8))

        guard let url = URL(string: apiURL.trimmingCharacters(in: CharacterSet(charactersIn: "/")) + "/api/print/jobs") else { throw IppFailure("The Print Server address is invalid.") }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        request.setValue("multipart/form-data; boundary=\(boundary)", forHTTPHeaderField: "Content-Type")
        let (data, response) = try await URLSession.shared.upload(for: request, from: payload)
        guard let http = response as? HTTPURLResponse, (200..<300).contains(http.statusCode) else {
            let message = (try? JSONDecoder().decode(IPPAPIError.self, from: data).error) ?? "The Print Server rejected the job."
            throw IppFailure(message)
        }
        return (try? JSONDecoder().decode(QueuedJob.self, from: data).id) ?? "accepted"
    }

    private func send(_ connection: NWConnection, statusCode: Int, contentType: String, body: Data) {
        var response = Data("HTTP/1.1 \(statusCode) \(statusText(statusCode))\r\nContent-Type: \(contentType)\r\nContent-Length: \(body.count)\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n".utf8)
        response.append(body)
        connection.send(content: response, completion: .contentProcessed { _ in connection.cancel() })
    }

    private func statusText(_ value: Int) -> String { value == 200 ? "OK" : (value == 413 ? "Payload Too Large" : (value == 404 ? "Not Found" : "Bad Request")) }
    private func normalizeMedia(_ value: String) -> String { ["na-letter": "letter", "na-legal": "legal", "iso-a4": "a4"][value] ?? value }
    private func safeName(_ value: String) -> String { String(value.unicodeScalars.map { CharacterSet.alphanumerics.union(CharacterSet(charactersIn: "-_.")).contains($0) ? Character($0) : "_" }.prefix(120)).replacingOccurrences(of: ".", with: "_") }
}

private final class HTTPState {
    var bytes = Data()
    private var headerEnd: Range<Data.Index>?
    private var bodyLength: Int?
    private var usesChunkedTransfer = false
    private(set) var method = ""
    private(set) var path = ""
    private(set) var contentLength = 0
    var body: Data? {
        guard let headerEnd else { return nil }
        let bodyStart = headerEnd.upperBound
        if usesChunkedTransfer {
            return Self.decodeChunkedBody(bytes.subdata(in: bodyStart..<bytes.count))
        }
        guard let bodyLength, bytes.count >= bodyStart + bodyLength else { return nil }
        return bytes.subdata(in: bodyStart..<(bodyStart + bodyLength))
    }
    var hasCompleteBody: Bool { body != nil }

    func parseHeaderIfNeeded() -> HTTPState? {
        if headerEnd != nil { return self }
        guard let range = bytes.range(of: Data("\r\n\r\n".utf8)) else { return nil }
        headerEnd = range
        let header = String(decoding: bytes[..<range.lowerBound], as: UTF8.self)
        let lines = header.components(separatedBy: "\r\n")
        let first = lines.first?.split(separator: " ") ?? []
        method = first.first.map(String.init) ?? ""
        path = first.dropFirst().first.map(String.init) ?? ""
        for line in lines.dropFirst() {
            let pair = line.split(separator: ":", maxSplits: 1).map(String.init)
            guard pair.count == 2 else { continue }
            let name = pair[0].trimmingCharacters(in: .whitespaces).lowercased()
            let value = pair[1].trimmingCharacters(in: .whitespaces)
            if name == "content-length" { contentLength = Int(value) ?? 0 }
            if name == "transfer-encoding" && value.lowercased().split(separator: ",").contains(where: { String($0).trimmingCharacters(in: .whitespaces) == "chunked" }) {
                usesChunkedTransfer = true
            }
        }
        bodyLength = usesChunkedTransfer ? nil : contentLength
        return self
    }

    private static func decodeChunkedBody(_ data: Data) -> Data? {
        var decoded = Data()
        var cursor = 0
        while true {
            guard let lineEnd = crlfIndex(in: data, from: cursor) else { return nil }
            let sizeLine = String(decoding: data[cursor..<lineEnd], as: UTF8.self)
            let sizeText = String(sizeLine.split(separator: ";", maxSplits: 1, omittingEmptySubsequences: false)[0])
                .trimmingCharacters(in: .whitespaces)
            guard let chunkSize = Int(sizeText, radix: 16), chunkSize >= 0 else { return nil }
            cursor = lineEnd + 2

            if chunkSize == 0 {
                if cursor + 2 <= data.count, data[cursor] == 13, data[cursor + 1] == 10 { return decoded }
                guard let trailersEnd = data.range(of: Data("\r\n\r\n".utf8), in: cursor..<data.count) else { return nil }
                return decoded
            }
            guard chunkSize <= 31 * 1024 * 1024,
                  decoded.count <= 31 * 1024 * 1024 - chunkSize,
                  cursor + chunkSize + 2 <= data.count,
                  data[cursor + chunkSize] == 13,
                  data[cursor + chunkSize + 1] == 10 else { return nil }
            decoded.append(data.subdata(in: cursor..<(cursor + chunkSize)))
            cursor += chunkSize + 2
        }
    }

    private static func crlfIndex(in data: Data, from start: Int) -> Int? {
        guard start + 1 < data.count else { return nil }
        for index in start..<(data.count - 1) where data[index] == 13 && data[index + 1] == 10 { return index }
        return nil
    }
}

private struct IPPRequest {
    let operation: UInt16
    let requestId: Int32
    let documentOffset: Int
    private let values: [String: Data]

    init(data: Data) throws {
        guard data.count >= 9 else { throw IppFailure("Invalid IPP request.") }
        operation = data.readUInt16(at: 2)
        requestId = data.readInt32(at: 4)
        var index = 8
        var lastName = ""
        var foundValues: [String: Data] = [:]
        var endOffset: Int?
        while index < data.count {
            let tag = data[index]; index += 1
            if tag == 0x03 { endOffset = index; break }
            if tag <= 0x0F { continue }
            guard index + 2 <= data.count else { break }
            let nameLength = Int(data.readUInt16(at: index)); index += 2
            if nameLength > 0 {
                guard index + nameLength <= data.count else { break }
                lastName = String(decoding: data[index..<(index + nameLength)], as: UTF8.self); index += nameLength
            }
            guard index + 2 <= data.count else { break }
            let length = Int(data.readUInt16(at: index)); index += 2
            guard index + length <= data.count else { break }
            if !lastName.isEmpty { foundValues[lastName.lowercased()] = data[index..<(index + length)].data }
            index += length
        }
        guard let endOffset else { throw IppFailure("IPP request is missing the end-of-attributes marker.") }
        documentOffset = endOffset
        values = foundValues
    }

    func text(_ name: String) -> String? { values[name.lowercased()].map { String(decoding: $0, as: UTF8.self) } }
    func integer(_ name: String) -> Int? { values[name.lowercased()].flatMap { $0.count >= 4 ? Int(Int32(bitPattern: $0.readUInt32(at: 0))) : nil } }
}

private enum IPPResponse {
    static func printerAttributes(requestId: Int32) -> Data {
        var writer = Writer(requestId: requestId, status: 0)
        writer.attribute(group: 1, tag: 0x47, name: "attributes-charset", value: "utf-8")
        writer.attribute(group: 1, tag: 0x48, name: "attributes-natural-language", value: "en")
        writer.attribute(group: 4, tag: 0x45, name: "printer-uri-supported", value: "ipp://127.0.0.1:9631/ipp/print")
        writer.attribute(group: 4, tag: 0x42, name: "printer-name", value: "HP Color LaserJet Enterprise 5700")
        writer.attribute(group: 4, tag: 0x41, name: "printer-make-and-model", value: "HP Color LaserJet Enterprise 5700 via Elevate")
        writer.attribute(group: 4, tag: 0x23, name: "printer-state", value: 3)
        writer.attribute(group: 4, tag: 0x22, name: "printer-is-accepting-jobs", value: true)
        writer.attribute(group: 4, tag: 0x44, name: "printer-state-reasons", value: "none")
        writer.attribute(group: 4, tag: 0x44, name: "ipp-versions-supported", value: "2.0")
        writer.attribute(group: 4, tag: 0x49, name: "document-format-supported", value: "application/pdf")
        writer.attribute(group: 4, tag: 0x49, name: "document-format-default", value: "application/pdf")
        writer.attribute(group: 4, tag: 0x44, name: "sides-supported", value: "one-sided")
        writer.attribute(group: 4, tag: 0x44, name: "sides-supported", value: "two-sided-long-edge")
        writer.attribute(group: 4, tag: 0x44, name: "sides-supported", value: "two-sided-short-edge")
        writer.attribute(group: 4, tag: 0x22, name: "color-supported", value: true)
        writer.attribute(group: 4, tag: 0x44, name: "media-supported", value: "na-letter")
        writer.attribute(group: 4, tag: 0x44, name: "media-supported", value: "na-legal")
        writer.attribute(group: 4, tag: 0x44, name: "media-supported", value: "iso-a4")
        return writer.finish()
    }

    static func success(requestId: Int32) -> Data { Writer(requestId: requestId, status: 0).finish() }
    static func jobSuccess(requestId: Int32, jobId: Int) -> Data {
        var writer = Writer(requestId: requestId, status: 0)
        writer.attribute(group: 2, tag: 0x21, name: "job-id", value: jobId)
        writer.attribute(group: 2, tag: 0x23, name: "job-state", value: 3)
        return writer.finish()
    }
    static func error(requestId: Int32, status: UInt16, message: String) -> Data {
        var writer = Writer(requestId: requestId, status: status)
        writer.attribute(group: 1, tag: 0x41, name: "status-message", value: String(message.prefix(200)))
        return writer.finish()
    }
}

private struct Writer {
    private var data = Data([2, 0])
    private var group: UInt8 = 0
    private var previousName: String?
    init(requestId: Int32, status: UInt16) { data.appendUInt16(status); data.appendInt32(requestId) }
    mutating func attribute(group next: UInt8, tag: UInt8, name: String, value: String) { add(group: next, tag: tag, name: name, bytes: Data(value.utf8)) }
    mutating func attribute(group next: UInt8, tag: UInt8, name: String, value: Int) { var bytes = Data(); bytes.appendInt32(Int32(value)); add(group: next, tag: tag, name: name, bytes: bytes) }
    mutating func attribute(group next: UInt8, tag: UInt8, name: String, value: Bool) { add(group: next, tag: tag, name: name, bytes: Data([value ? 1 : 0])) }
    private mutating func add(group next: UInt8, tag: UInt8, name: String, bytes value: Data) {
        if group != next { data.append(next); group = next; previousName = nil }
        data.append(tag)
        let nameData = previousName == name ? Data() : Data(name.utf8)
        data.appendUInt16(UInt16(nameData.count)); data.append(nameData)
        data.appendUInt16(UInt16(value.count)); data.append(value)
        previousName = name
    }
    func finish() -> Data { data + Data([3]) }
}

private struct HTTPParsedRequest { let method: String; let path: String; let contentLength: Int }
private struct IppFailure: LocalizedError { let message: String; init(_ message: String) { self.message = message }; var errorDescription: String? { message } }
private struct IPPAPIError: Decodable { let error: String }
private struct QueuedJob: Decodable { let id: String }
private extension Data {
    var data: Data { Data(self) }
    func readUInt16(at index: Int) -> UInt16 { UInt16(self[index]) << 8 | UInt16(self[index + 1]) }
    func readUInt32(at index: Int) -> UInt32 { UInt32(self[index]) << 24 | UInt32(self[index + 1]) << 16 | UInt32(self[index + 2]) << 8 | UInt32(self[index + 3]) }
    func readInt32(at index: Int) -> Int32 { Int32(bitPattern: readUInt32(at: index)) }
    mutating func appendUInt16(_ value: UInt16) { append(UInt8(value >> 8)); append(UInt8(value & 0xff)) }
    mutating func appendInt32(_ value: Int32) { let bits = UInt32(bitPattern: value); append(UInt8(bits >> 24)); append(UInt8((bits >> 16) & 0xff)); append(UInt8((bits >> 8) & 0xff)); append(UInt8(bits & 0xff)) }
}
