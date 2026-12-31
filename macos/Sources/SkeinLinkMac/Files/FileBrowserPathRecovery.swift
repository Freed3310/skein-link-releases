import Foundation

struct FileBrowserPathRecovery {
    enum Step {
        case list(directoryID: String, offset: Int)
        case finish([FileBrowserLocation])
    }

    private let wanted: [FileBrowserLocation]
    private var resolved: [FileBrowserLocation]
    private var candidate: FileBrowserLocation?
    private var ambiguousName = false

    init(path: [FileBrowserLocation]) {
        wanted = path
        resolved = [path[0]]
    }

    mutating func consume(entries: [StorageEntry], offset: Int, total: Int, limit: Int) -> Step {
        guard resolved.count < wanted.count else { return .finish(resolved) }
        let target = wanted[resolved.count]
        let directories = entries.filter(\.isDirectory)
        if let exact = directories.first(where: { $0.entryId == target.id }) {
            return advance(exact)
        }
        for entry in directories where entry.name == target.name {
            let match = FileBrowserLocation(id: entry.entryId, name: entry.name)
            if let candidate, candidate.id != match.id { ambiguousName = true }
            else { candidate = match }
        }
        if limit > 0, offset < total - limit {
            guard !entries.isEmpty, offset < 2_500_000 - limit else { return .finish(resolved) }
            return .list(directoryID: resolved.last!.id, offset: offset + limit)
        }
        guard !ambiguousName, let candidate else { return .finish(resolved) }
        return advance(candidate)
    }

    private mutating func advance(_ entry: StorageEntry) -> Step {
        advance(FileBrowserLocation(id: entry.entryId, name: entry.name))
    }

    private mutating func advance(_ location: FileBrowserLocation) -> Step {
        guard !resolved.contains(where: { $0.id == location.id }) else { return .finish(resolved) }
        resolved.append(location)
        candidate = nil
        ambiguousName = false
        if resolved.count == wanted.count { return .finish(resolved) }
        return .list(directoryID: location.id, offset: 0)
    }
}
