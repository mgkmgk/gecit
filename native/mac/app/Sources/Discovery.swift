// Geçit — UDP keşif (PROTOKOL.md §1), BSD soketleri, ana kuyrukta

import Foundation
import Darwin

let DISCOVERY_PORT: UInt16 = 45889
let DATA_PORT: UInt16 = 45890

struct Peer {
    let id: String
    var name: String
    var platform: String
    var role: String
    var ip: String
    var port: UInt16
    var lastSeen: Date
}

func isLanAddress(_ ip: String) -> Bool {
    let ip = ip.hasPrefix("::ffff:") ? String(ip.dropFirst(7)) : ip
    let parts = ip.split(separator: ".", omittingEmptySubsequences: false).map { Int($0) }
    guard parts.count == 4, parts.allSatisfy({ $0 != nil && $0! >= 0 && $0! <= 255 }) else { return false }
    let a = parts[0]!, b = parts[1]!
    return a == 10 || a == 127 || (a == 172 && b >= 16 && b <= 31) || (a == 192 && b == 168) || (a == 169 && b == 254)
}

func cleanText(_ s: String?, max: Int = 64) -> String {
    guard let s = s else { return "" }
    let filtered = s.unicodeScalars.filter { !($0.value < 0x20 || $0.value == 0x7f) }
    var out = String(String.UnicodeScalarView(filtered))
    // JS .slice(0, max) UTF-16 birimi sayar
    if out.utf16.count > max {
        out = String(decoding: Array(out.utf16.prefix(max)), as: UTF16.self)
    }
    return out
}

func localIPv4s() -> [String] {
    var out: [String] = []
    var ifaddr: UnsafeMutablePointer<ifaddrs>?
    guard getifaddrs(&ifaddr) == 0, let first = ifaddr else { return out }
    defer { freeifaddrs(ifaddr) }
    var p: UnsafeMutablePointer<ifaddrs>? = first
    while let cur = p {
        let flags = Int32(cur.pointee.ifa_flags)
        if let sa = cur.pointee.ifa_addr, sa.pointee.sa_family == UInt8(AF_INET),
           flags & IFF_LOOPBACK == 0, flags & IFF_UP != 0 {
            var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
            getnameinfo(sa, socklen_t(sa.pointee.sa_len), &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST)
            out.append(String(cString: host))
        }
        p = cur.pointee.ifa_next
    }
    return out
}

final class Discovery {
    var onPeersChanged: (() -> Void)?
    var onPeerSeen: ((Peer) -> Void)?
    private(set) var peers: [String: Peer] = [:]

    private var fd: Int32 = -1
    private var source: DispatchSourceRead?
    private var broadcastTimer: Timer?
    private var pruneTimer: Timer?
    private let announce: () -> String

    init(announce: @escaping () -> String) {
        self.announce = announce
    }

    func start() {
        fd = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP)
        guard fd >= 0 else { return }
        var yes: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
        setsockopt(fd, SOL_SOCKET, SO_REUSEPORT, &yes, socklen_t(MemoryLayout<Int32>.size))
        setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &yes, socklen_t(MemoryLayout<Int32>.size))
        _ = fcntl(fd, F_SETFL, fcntl(fd, F_GETFL) | O_NONBLOCK)

        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = DISCOVERY_PORT.bigEndian
        addr.sin_addr.s_addr = INADDR_ANY
        let rc = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) }
        }
        if rc != 0 { Log.add("Keşif soketi uyarısı: bağlanamadı (\(errno))") }

        let src = DispatchSource.makeReadSource(fileDescriptor: fd, queue: .main)
        src.setEventHandler { [weak self] in self?.readPackets() }
        src.resume()
        source = src

        broadcastTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in self?.broadcast() }
        pruneTimer = Timer.scheduledTimer(withTimeInterval: 3, repeats: true) { [weak self] _ in self?.prune() }
        broadcast()
    }

    private func broadcast() {
        guard fd >= 0 else { return }
        let payload = Array(announce().utf8)
        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = DISCOVERY_PORT.bigEndian
        addr.sin_addr.s_addr = INADDR_BROADCAST
        _ = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                sendto(fd, payload, payload.count, 0, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
    }

    private func readPackets() {
        var buf = [UInt8](repeating: 0, count: 2048)
        while true {
            var from = sockaddr_in()
            var len = socklen_t(MemoryLayout<sockaddr_in>.size)
            let n = withUnsafeMutablePointer(to: &from) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { recvfrom(fd, &buf, buf.count, 0, $0, &len) }
            }
            if n <= 0 { return }
            if n > 1024 { continue }
            var ipBuf = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
            var a = from.sin_addr
            inet_ntop(AF_INET, &a, &ipBuf, socklen_t(INET_ADDRSTRLEN))
            let ip = String(cString: ipBuf)
            handle(Data(buf[0..<n]), ip: ip)
        }
    }

    var ownId: String = ""

    private func handle(_ data: Data, ip: String) {
        guard isLanAddress(ip), let m = Msg(data: data), m.str("app") == "gecit",
              let id = m.str("id"), !id.isEmpty, id.count <= 64, id != ownId,
              let role = m.str("role"), role == "host" || role == "client" else { return }
        if peers[id] == nil && peers.count >= 32 { return }
        var port = DATA_PORT
        if let p = m.num("port"), p == p.rounded(), p > 0, p < 65536 { port = UInt16(p) }
        let plat = m.str("platform")
        let peer = Peer(id: id, name: cleanText(m.str("name")).isEmpty ? "Bilinmeyen cihaz" : cleanText(m.str("name")),
                        platform: ["win32", "darwin", "linux"].contains(plat ?? "") ? plat! : "win32",
                        role: role, ip: ip, port: port, lastSeen: Date())
        let isNew = peers[id] == nil || peers[id]!.ip != ip || peers[id]!.name != peer.name
        peers[id] = peer
        if isNew { onPeersChanged?() }
        onPeerSeen?(peer)
    }

    private func prune() {
        let now = Date()
        let before = peers.count
        peers = peers.filter { now.timeIntervalSince($0.value.lastSeen) <= 7 }
        if peers.count != before { onPeersChanged?() }
    }
}
