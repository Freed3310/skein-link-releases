using System.Text.Json;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Personal;

public enum PersonalSection
{
    Messages,
    Contacts,
    GoogleMessages
}

public sealed record RemoteCall(
    string State = "idle",
    string PhoneNumber = "",
    string DisplayName = "",
    long StartedAt = 0,
    bool IsDoNotDisturbActive = false);

internal sealed class PersistedReadMarks
{
    public bool HasBaseline { get; set; }
    public Dictionary<string, long> ReadMarks { get; set; } = new(StringComparer.Ordinal);
}

public sealed class PersonalDataStore
{
    private readonly object _lock = new();
    private readonly string? _readMarksPath;
    private readonly Dictionary<string, long> _readMarks = new(StringComparer.Ordinal);
    private bool _hasReadBaseline;

    private PersonalSection _section = PersonalSection.Messages;
    private List<ContactInfo> _contacts = [];
    private string? _selectedContactId;
    private string _contactSearchText = string.Empty;

    private List<SmsConversation> _threads = [];
    private List<SmsItem> _messages = [];
    private string? _selectedThreadId;
    private string _messageSearchText = string.Empty;
    private readonly Dictionary<string, string> _drafts = new(StringComparer.Ordinal);
    private string SelectedDraftLocked
    {
        get => _selectedThreadId is { } id ? _drafts.GetValueOrDefault(id, "") : "";
        set
        {
            if (_selectedThreadId is not { } id) return;
            if (value.Length == 0) _drafts.Remove(id);
            else _drafts[id] = value;
        }
    }

    private void MergePlaceholderLocked(string placeholder, string realId)
    {
        if (_drafts.Remove(placeholder, out var draft)) _drafts[realId] = draft;
        if (_selectedThreadId == placeholder) _selectedThreadId = realId;
    }

    private int _googleMessagesReload;
    private bool _isLoading;
    private string? _error;

    private RemoteCall _call = new();
    private bool _callConnectionAvailable;
    private long _lastEndedStartedAt;
    private DateTimeOffset _lastIdleAtUtc = DateTimeOffset.MinValue;

    private string? _currentContactsRequestId;
    private string? _currentThreadsRequestId;
    private string? _currentThreadRequestId;
    private readonly Dictionary<string, ContactInfo> _pendingContactSaves = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Address, string Text, bool IsMms)> _pendingOutgoingSms = new(StringComparer.Ordinal);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public event Action? Changed;

    public PersonalDataStore(string? persistenceFilePath = null)
    {
        _readMarksPath = persistenceFilePath;
        LoadReadMarks();
    }

    private bool _isWindowOpen;

    public bool IsWindowOpen
    {
        get { lock (_lock) return _isWindowOpen; }
        set { lock (_lock) _isWindowOpen = value; }
    }

    public bool IsReadingMessages
    {
        get { lock (_lock) return _isWindowOpen && _section == PersonalSection.Messages; }
    }

    public PersonalSection Section
    {
        get { lock (_lock) return _section; }
        set
        {
            bool changed = false;
            lock (_lock)
            {
                if (_section != value)
                {
                    _section = value;
                    _error = null;
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke();
        }
    }

    public IReadOnlyList<ContactInfo> Contacts
    {
        get { lock (_lock) return _contacts.ToList(); }
    }

    public string? SelectedContactId
    {
        get { lock (_lock) return _selectedContactId; }
        set
        {
            bool changed = false;
            lock (_lock)
            {
                if (_selectedContactId != value)
                {
                    _selectedContactId = value;
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke();
        }
    }

    public ContactInfo? SelectedContact
    {
        get
        {
            lock (_lock)
            {
                return _selectedContactId is null
                    ? null
                    : _contacts.FirstOrDefault(c => c.ContactId == _selectedContactId);
            }
        }
    }

    public string ContactSearchText
    {
        get { lock (_lock) return _contactSearchText; }
        set
        {
            bool changed = false;
            lock (_lock)
            {
                if (_contactSearchText != value)
                {
                    _contactSearchText = value ?? string.Empty;
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke();
        }
    }

    public IReadOnlyList<SmsConversation> Threads
    {
        get { lock (_lock) return _threads.ToList(); }
    }

    public IReadOnlyList<SmsItem> Messages
    {
        get { lock (_lock) return _messages.ToList(); }
    }

    public string? SelectedThreadId
    {
        get { lock (_lock) return _selectedThreadId; }
        set
        {
            bool changed = false;
            lock (_lock)
            {
                if (_selectedThreadId != value)
                {
                    _selectedThreadId = value;
                    _messages = [];
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke();
        }
    }

    public SmsConversation? SelectedThread
    {
        get
        {
            lock (_lock)
            {
                return _selectedThreadId is null
                    ? null
                    : _threads.FirstOrDefault(t => ConversationId(t) == _selectedThreadId);
            }
        }
    }

    public string MessageSearchText
    {
        get { lock (_lock) return _messageSearchText; }
        set
        {
            bool changed = false;
            lock (_lock)
            {
                if (_messageSearchText != value)
                {
                    _messageSearchText = value ?? string.Empty;
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke();
        }
    }

    public string Draft
    {
        get { lock (_lock) return SelectedDraftLocked; }
        set
        {
            lock (_lock) SelectedDraftLocked = value ?? string.Empty;
        }
    }

    public int GoogleMessagesReload
    {
        get { lock (_lock) return _googleMessagesReload; }
    }

    public bool IsLoadingThread
    {
        get { lock (_lock) return _currentThreadRequestId is not null && _error is null; }
    }

    public bool IsLoading
    {
        get { lock (_lock) return _isLoading; }
    }

    public string? Error
    {
        get { lock (_lock) return _error; }
    }

    public RemoteCall Call
    {
        get { lock (_lock) return _call; }
    }

    public bool CallConnectionAvailable
    {
        get { lock (_lock) return _callConnectionAvailable; }
    }

    public int UnreadThreadCount
    {
        get
        {
            lock (_lock)
            {
                return _threads.Count(IsUnreadLocked);
            }
        }
    }

    public static string ConversationId(SmsConversation thread) =>
        string.IsNullOrEmpty(thread.ThreadId) ? $"address:{thread.Address}" : thread.ThreadId;

    public bool IsUnread(SmsConversation thread)
    {
        lock (_lock) return IsUnreadLocked(thread);
    }

    private bool IsUnreadLocked(SmsConversation thread)
    {
        if (string.IsNullOrEmpty(thread.ThreadId)) return false;
        return thread.Timestamp > _readMarks.GetValueOrDefault(thread.ThreadId, 0);
    }

    public IReadOnlyList<ContactInfo> FilteredContacts()
    {
        lock (_lock)
        {
            var q = _contactSearchText.Trim();
            if (q.Length == 0) return _contacts.ToList();
            var qIdentity = PhoneNumberFormatting.PhoneIdentity(q);
            return _contacts.Where(c =>
                c.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.Phones.Any(p =>
                    p.Number.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (qIdentity.Length >= 3 && PhoneNumberFormatting.PhoneIdentity(p.Number).Contains(qIdentity, StringComparison.Ordinal))))
                .ToList();
        }
    }

    public IReadOnlyList<SmsConversation> FilteredThreads()
    {
        lock (_lock)
        {
            var q = _messageSearchText.Trim();
            if (q.Length == 0) return _threads.ToList();
            var digits = new string(q.Where(char.IsDigit).ToArray());
            bool phoneQuery = digits.Length >= 3 && q.All(c => char.IsDigit(c) || "+ ()-.".Contains(c));
            return _threads.Where(t =>
                t.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Address.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (phoneQuery && new string(t.Address.Where(char.IsDigit).ToArray()).Contains(digits, StringComparison.Ordinal)) ||
                t.Preview.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public void TriggerGoogleMessagesReload()
    {
        lock (_lock) _googleMessagesReload++;
        Changed?.Invoke();
    }

    public void BeginLoading()
    {
        lock (_lock)
        {
            _isLoading = true;
            _error = null;
        }
        Changed?.Invoke();
    }

    public void BeginLoadingContacts(string requestId)
    {
        lock (_lock)
        {
            _currentContactsRequestId = requestId;
            _isLoading = true;
            _error = null;
        }
        Changed?.Invoke();
    }

    public void BeginLoadingThreads(string requestId)
    {
        lock (_lock)
        {
            _currentThreadsRequestId = requestId;
            _isLoading = true;
            _error = null;
        }
        Changed?.Invoke();
    }

    public void BeginLoadingThread(string requestId)
    {
        lock (_lock)
        {
            _currentThreadRequestId = requestId;
            _isLoading = true;
            _error = null;
        }
        Changed?.Invoke();
    }

    public void Fail(string error)
    {
        lock (_lock)
        {
            _isLoading = false;
            _error = error;
        }
        Changed?.Invoke();
    }

    public void ClearError()
    {
        lock (_lock) _error = null;
        Changed?.Invoke();
    }

    public void ApplyContacts(string requestId, IReadOnlyList<ContactInfo> contacts, string? error)
    {
        lock (_lock)
        {
            if (_currentContactsRequestId != requestId)
                return;
            _currentContactsRequestId = null;
            _isLoading = false;
            if (error is not null)
            {
                _error = error;
            }
            else
            {
                _error = null;
                _contacts = contacts.OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
                if (_selectedContactId is not null && _contacts.All(c => c.ContactId != _selectedContactId))
                    _selectedContactId = _contacts.FirstOrDefault()?.ContactId;
                else if (_selectedContactId is null && _contacts.Count > 0)
                    _selectedContactId = _contacts[0].ContactId;
            }
        }
        Changed?.Invoke();
    }

    public void BeginSavingContact(string requestId, ContactInfo pending)
    {
        lock (_lock)
        {
            _pendingContactSaves[requestId] = pending;
            _isLoading = true;
            _error = null;
        }
        Changed?.Invoke();
    }

    public void ApplyContactSaveResult(string requestId, string contactId, bool accepted, ContactInfo? contact, string? error)
    {
        lock (_lock)
        {
            ContactInfo? pending = null;
            if (_pendingContactSaves.Remove(requestId, out var p)) pending = p;
            _isLoading = false;
            if (!accepted)
            {
                _error = error ?? "unavailable";
            }
            else
            {
                _error = null;
                var saved = contact ?? (pending is null ? null : pending with
                {
                    ContactId = string.IsNullOrEmpty(contactId) ? pending.ContactId : contactId
                });
                if (saved is not null && !string.IsNullOrEmpty(saved.ContactId))
                {
                    int idx = _contacts.FindIndex(c => c.ContactId == saved.ContactId);
                    if (idx >= 0) _contacts[idx] = saved;
                    else _contacts.Add(saved);
                    _contacts = _contacts.OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
                    _selectedContactId = saved.ContactId;
                }
            }
        }
        Changed?.Invoke();
    }

    public void ApplyContactDelete(string contactId, bool accepted, string? error)
    {
        lock (_lock)
        {
            _isLoading = false;
            if (!accepted)
            {
                _error = error ?? "unavailable";
            }
            else
            {
                _error = null;
                _contacts.RemoveAll(c => c.ContactId == contactId);
                if (_selectedContactId == contactId)
                    _selectedContactId = _contacts.FirstOrDefault()?.ContactId;
            }
        }
        Changed?.Invoke();
    }

    public void ApplyThreads(string requestId, IReadOnlyList<SmsConversation> threads, string? error)
    {
        lock (_lock)
        {
            if (_currentThreadsRequestId != requestId)
                return;
            _currentThreadsRequestId = null;
            _isLoading = false;
            if (error is not null)
            {
                _error = error;
            }
            else
            {
                _error = null;
                var incomingIdentities = new HashSet<string>(
                    threads.Select(t => PhoneNumberFormatting.PhoneIdentity(t.Address)).Where(id => id.Length > 0),
                    StringComparer.Ordinal);
                var keptPlaceholders = _threads
                    .Where(t => string.IsNullOrEmpty(t.ThreadId) &&
                                !incomingIdentities.Contains(PhoneNumberFormatting.PhoneIdentity(t.Address)))
                    .ToList();

                var merged = new List<SmsConversation>(threads.Count + keptPlaceholders.Count);
                merged.AddRange(threads);
                merged.AddRange(keptPlaceholders);
                _threads = merged;

                if (!_hasReadBaseline)
                {
                    _hasReadBaseline = true;
                    foreach (var t in threads)
                    {
                        if (!string.IsNullOrEmpty(t.ThreadId) && t.Timestamp > 0)
                            _readMarks[t.ThreadId] = Math.Max(_readMarks.GetValueOrDefault(t.ThreadId, 0), t.Timestamp);
                    }
                    SaveReadMarksLocked();
                }

                foreach (var placeholder in _drafts.Keys.Append(_selectedThreadId ?? "")
                             .Where(id => id.StartsWith("address:", StringComparison.Ordinal)).Distinct().ToArray())
                {
                    var identity = PhoneNumberFormatting.PhoneIdentity(placeholder["address:".Length..]);
                    var match = threads.FirstOrDefault(t => t.ThreadId.Length > 0 && identity.Length > 0 &&
                        PhoneNumberFormatting.PhoneIdentity(t.Address) == identity);
                    if (match is not null) MergePlaceholderLocked(placeholder, match.ThreadId);
                }
                if (_selectedThreadId is null || !_threads.Any(t => ConversationId(t) == _selectedThreadId))
                {
                    _selectedThreadId = _threads.FirstOrDefault() is { } first ? ConversationId(first) : null;
                    _messages = [];
                }
            }
        }
        Changed?.Invoke();
    }

    public void ApplyThread(string requestId, string threadId, string address, string displayName, IReadOnlyList<SmsItem> messages, string? error)
    {
        lock (_lock)
        {
            if (_currentThreadRequestId != requestId)
                return;
            _currentThreadRequestId = null;
            _isLoading = false;
            if (error is not null)
            {
                _error = error;
            }
            else
            {
                _error = null;
                bool matches = false;
                if (_selectedThreadId == threadId && !string.IsNullOrEmpty(threadId))
                {
                    matches = true;
                }
                else if (string.IsNullOrEmpty(threadId) && _selectedThreadId is not null)
                {
                    var selected = _threads.FirstOrDefault(t => ConversationId(t) == _selectedThreadId);
                    var incomingId = PhoneNumberFormatting.PhoneIdentity(address);
                    if (selected is not null && incomingId.Length > 0 &&
                        PhoneNumberFormatting.PhoneIdentity(selected.Address) == incomingId)
                    {
                        matches = true;
                    }
                }
                else if (!string.IsNullOrEmpty(threadId) && _selectedThreadId is not null &&
                         _selectedThreadId.StartsWith("address:", StringComparison.Ordinal))
                {
                    var selAddr = _selectedThreadId["address:".Length..];
                    var incomingId = PhoneNumberFormatting.PhoneIdentity(address);
                    if (incomingId.Length > 0 && PhoneNumberFormatting.PhoneIdentity(selAddr) == incomingId)
                    {
                        matches = true;
                        var idx = _threads.FindIndex(t => ConversationId(t) == _selectedThreadId);
                        if (idx >= 0) _threads[idx] = _threads[idx] with { ThreadId = threadId };
                        MergePlaceholderLocked(_selectedThreadId, threadId);
                    }
                }

                if (matches)
                {
                    _messages = messages.ToList();
                    if (!string.IsNullOrEmpty(threadId))
                    {
                        var thread = _threads.FirstOrDefault(t => t.ThreadId == threadId);
                        long markTs = Math.Max(
                            thread?.Timestamp ?? 0,
                            messages.Count > 0 ? messages.Max(m => m.Timestamp) : 0);
                        if (markTs > _readMarks.GetValueOrDefault(threadId, 0))
                        {
                            _readMarks[threadId] = markTs;
                            SaveReadMarksLocked();
                        }
                    }
                }
            }
        }
        Changed?.Invoke();
    }

    public SmsConversation BeginNewThread(string address)
    {
        SmsConversation result;
        lock (_lock)
        {
            _section = PersonalSection.Messages;
            _error = null;

            var identity = PhoneNumberFormatting.PhoneIdentity(address);
            var existing = _threads.FirstOrDefault(t =>
                identity.Length > 0 && PhoneNumberFormatting.PhoneIdentity(t.Address) == identity);
            if (existing is not null)
            {
                _selectedThreadId = ConversationId(existing);
                _messages = [];
                result = existing;
            }
            else
            {
                result = new SmsConversation(
                    ThreadId: "",
                    Address: address.Trim(),
                    DisplayName: address.Trim(),
                    Preview: "",
                    Timestamp: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    UnreadCount: 0);
                _threads.Insert(0, result);
                _selectedThreadId = ConversationId(result);
                _messages = [];
            }
        }
        Changed?.Invoke();
        return result;
    }

    public void MarkAllRead()
    {
        bool changed = false;
        lock (_lock)
        {
            _hasReadBaseline = true;
            foreach (var t in _threads)
            {
                if (string.IsNullOrEmpty(t.ThreadId)) continue;
                long prev = _readMarks.GetValueOrDefault(t.ThreadId, 0);
                if (t.Timestamp > prev)
                {
                    _readMarks[t.ThreadId] = t.Timestamp;
                    changed = true;
                }
            }
            if (changed) SaveReadMarksLocked();
        }
        if (changed) Changed?.Invoke();
    }

    public void BeginSending(string requestId, string address, string text, bool isMms = false)
    {
        lock (_lock)
        {
            _pendingOutgoingSms[requestId] = (address, text, isMms);
            _isLoading = true;
            _error = null;
        }
        Changed?.Invoke();
    }

    public void ApplySendResult(string requestId, bool accepted, string? error)
    {
        lock (_lock)
        {
            if (!_pendingOutgoingSms.Remove(requestId, out var pending)) return;
            _isLoading = false;
            if (!accepted)
            {
                _error = error ?? "unavailable";
            }
            else
            {
                _error = null;
                var target = _threads.FirstOrDefault(t => t.Address == pending.Address);
                var targetId = target is null ? null : ConversationId(target);
                if (targetId is not null && _drafts.TryGetValue(targetId, out var draft) && draft.Trim() == pending.Text)
                    _drafts.Remove(targetId);
                if (!pending.IsMms)
                {
                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var optimistic = new SmsItem(
                        MessageId: $"local:{requestId}",
                        Body: pending.Text,
                        Timestamp: now,
                        Outgoing: true);
                    if (targetId is not null && _selectedThreadId == targetId) _messages.Add(optimistic);

                    int idx = target is null ? -1 : _threads.IndexOf(target);
                    if (idx >= 0)
                    {
                        var updated = _threads[idx] with { Preview = pending.Text, Timestamp = now };
                        _threads.RemoveAt(idx);
                        _threads.Insert(0, updated);
                        if (!string.IsNullOrEmpty(updated.ThreadId))
                        {
                            _readMarks[updated.ThreadId] = now;
                            SaveReadMarksLocked();
                        }
                    }
                }
            }
        }
        Changed?.Invoke();
    }

    public void ApplySmsDelete(string messageId, bool accepted, string? error)
    {
        lock (_lock)
        {
            _isLoading = false;
            if (!accepted)
            {
                _error = error ?? "unavailable";
            }
            else
            {
                _error = null;
                if (messageId.StartsWith("thread:", StringComparison.Ordinal))
                {
                    var tid = messageId["thread:".Length..];
                    _threads.RemoveAll(t => t.ThreadId == tid);
                    _drafts.Remove(tid);
                    if (_selectedThreadId == tid)
                    {
                        _messages = [];
                        _selectedThreadId = _threads.FirstOrDefault() is { } first ? ConversationId(first) : null;
                    }
                }
                else
                {
                    _messages.RemoveAll(m => m.MessageId == messageId);
                }
            }
        }
        Changed?.Invoke();
    }

    public bool CallConnectionChanged(bool connected)
    {
        bool stateChanged = false;
        lock (_lock)
        {
            if (_callConnectionAvailable == connected) return false;
            _callConnectionAvailable = connected;
            if (!connected)
            {
                _currentThreadRequestId = _currentThreadsRequestId = _currentContactsRequestId = null;
                _pendingOutgoingSms.Clear();
                _pendingContactSaves.Clear();
                if (_isLoading) _error = "Device is disconnected";
                _isLoading = false;
            }
            if (!connected && _call.State != "idle")
            {
                _call = new RemoteCall();
                stateChanged = true;
            }
        }
        if (stateChanged) Changed?.Invoke();
        return stateChanged;
    }

    public bool ApplyCall(string state, string phoneNumber, string displayName, long startedAt, bool isDoNotDisturbActive)
    {
        bool updated = false;
        lock (_lock)
        {
            if (!_callConnectionAvailable) return false;
            if (_call.State != "idle" &&
                state == "ringing" &&
                !string.IsNullOrEmpty(_call.PhoneNumber) &&
                !string.IsNullOrEmpty(phoneNumber) &&
                _call.PhoneNumber != phoneNumber)
            {
                return false;
            }

            var normalizedState = state is "ringing" or "active" ? state : "idle";
            var now = DateTimeOffset.UtcNow;

            if (normalizedState == "active" &&
                startedAt > 0 &&
                startedAt == _lastEndedStartedAt &&
                now - _lastIdleAtUtc < TimeSpan.FromSeconds(15))
            {
                return false;
            }

            if (normalizedState == "idle" && _call.State != "idle")
            {
                _lastEndedStartedAt = _call.StartedAt;
                _lastIdleAtUtc = now;
            }

            var next = normalizedState == "idle"
                ? new RemoteCall()
                : new RemoteCall(
                    State: normalizedState,
                    PhoneNumber: phoneNumber ?? string.Empty,
                    DisplayName: displayName ?? string.Empty,
                    StartedAt: startedAt,
                    IsDoNotDisturbActive: isDoNotDisturbActive);

            if (next != _call)
            {
                _call = next;
                updated = true;
            }
        }
        if (updated) Changed?.Invoke();
        return updated;
    }

    private void LoadReadMarks()
    {
        if (string.IsNullOrEmpty(_readMarksPath)) return;
        try
        {
            if (!File.Exists(_readMarksPath)) return;
            var json = File.ReadAllText(_readMarksPath);
            var persisted = JsonSerializer.Deserialize<PersistedReadMarks>(json);
            if (persisted is null) return;
            _hasReadBaseline = persisted.HasBaseline;
            foreach (var (k, v) in persisted.ReadMarks)
            {
                if (!string.IsNullOrEmpty(k)) _readMarks[k] = v;
            }
        }
        catch
        {
        }
    }

    private void SaveReadMarksLocked()
    {
        if (string.IsNullOrEmpty(_readMarksPath)) return;
        try
        {
            var dir = Path.GetDirectoryName(_readMarksPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var data = new PersistedReadMarks
            {
                HasBaseline = _hasReadBaseline,
                ReadMarks = new Dictionary<string, long>(_readMarks, StringComparer.Ordinal)
            };
            var tmp = _readMarksPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOptions));
            File.Move(tmp, _readMarksPath, overwrite: true);
        }
        catch
        {
        }
    }
}
