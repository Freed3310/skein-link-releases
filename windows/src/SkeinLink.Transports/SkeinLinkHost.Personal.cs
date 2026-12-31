using SkeinLink.Core.Personal;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Transports;

public sealed partial class SkeinLinkHost
{
    public PersonalDataStore PersonalData { get; }

    public event Action? PersonalDataChanged;
    public event Action? CallStateChanged;

    public async Task<Message.DataPermissionStatus?> CheckDataPermissionsAsync(TimeSpan? timeout = null)
    {
        if (!IsConnected) return null;
        var requestId = Guid.NewGuid().ToString("D");
        var tcs = new TaskCompletionSource<Message.DataPermissionStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_stateLock) _pendingPermissionChecks[requestId] = tcs;

        try
        {
            await SendPersonalDataAsync(new Message.DataPermissionStatusRequest(requestId)).ConfigureAwait(false);
            var wait = timeout ?? TimeSpan.FromSeconds(5);
            using var cts = new CancellationTokenSource(wait);
            await using var reg = cts.Token.Register(() => tcs.TrySetCanceled());
            return await tcs.Task.ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
        finally
        {
            lock (_stateLock) _pendingPermissionChecks.Remove(requestId);
        }
    }

    public Task RequestContactsAsync(string query = "")
    {
        var requestId = Guid.NewGuid().ToString("D");
        PersonalData.BeginLoadingContacts(requestId);
        return SendPersonalDataAsync(new Message.ContactListRequest(requestId, query));
    }

    public Task SaveContactAsync(string contactId, string displayName, IReadOnlyList<ContactPhone> phones)
    {
        var trimmedName = displayName.Trim();
        var cleanedPhones = phones
            .Select(p => new ContactPhone(
                string.IsNullOrWhiteSpace(p.Label) ? "mobile" : p.Label.Trim(),
                p.Number.Trim()))
            .Where(p => PhoneNumberFormatting.HasNumber(p.Number))
            .ToList();

        if (trimmedName.Length == 0 || cleanedPhones.Count == 0)
        {
            PersonalData.Fail("invalid_request");
            return Task.CompletedTask;
        }

        var requestId = Guid.NewGuid().ToString("D");
        var pending = new ContactInfo(contactId, trimmedName, cleanedPhones);
        PersonalData.BeginSavingContact(requestId, pending);
        return SendPersonalDataAsync(new Message.ContactSave(requestId, contactId, trimmedName, cleanedPhones));
    }

    public Task DeleteContactAsync(string contactId)
    {
        if (string.IsNullOrWhiteSpace(contactId))
        {
            PersonalData.Fail("invalid_request");
            return Task.CompletedTask;
        }
        var requestId = Guid.NewGuid().ToString("D");
        PersonalData.BeginLoading();
        return SendPersonalDataAsync(new Message.ContactDelete(requestId, contactId));
    }

    public Task RequestSmsThreadsAsync()
    {
        var requestId = Guid.NewGuid().ToString("D");
        PersonalData.BeginLoadingThreads(requestId);
        return SendPersonalDataAsync(new Message.SmsThreadsRequest(requestId));
    }

    public Task RequestSmsThreadAsync(SmsConversation conversation)
    {
        var requestId = Guid.NewGuid().ToString("D");
        PersonalData.BeginLoadingThread(requestId);
        return SendPersonalDataAsync(new Message.SmsThreadRequest(requestId, conversation.ThreadId, conversation.Address));
    }

    public Task StartSmsThreadAsync(string address)
    {
        var trimmed = address.Trim();
        if (!PhoneNumberFormatting.HasNumber(trimmed))
        {
            return Task.CompletedTask;
        }
        var conv = PersonalData.BeginNewThread(trimmed);
        return RequestSmsThreadAsync(conv);
    }

    public Task SendSmsAsync(string address, string text)
    {
        var trimmedText = text.Trim();
        var trimmedAddress = address.Trim();
        if (trimmedAddress.Length == 0 || trimmedText.Length == 0)
            return Task.CompletedTask;

        var requestId = Guid.NewGuid().ToString("D");
        PersonalData.BeginSending(requestId, trimmedAddress, trimmedText);
        return SendPersonalDataAsync(new Message.SendSms(requestId, trimmedAddress, trimmedText));
    }

    public Task SendMmsAsync(string address, string filePath, string? caption = null)
    {
        var trimmedAddress = address.Trim();
        if (trimmedAddress.Length == 0)
            return Task.CompletedTask;

        if (!HasBulkConnection || _fileServer is null)
        {
            PersonalData.Fail("unavailable");
            return Task.CompletedTask;
        }

        string text = (caption ?? PersonalData.Draft).Trim();
        try
        {
            var requestId = Guid.NewGuid().ToString("D");
            var staged = _fileServer.StageDownload(filePath, requestId);
            int port = _fileServer.ListeningPort > 0 ? _fileServer.ListeningPort : ProtocolConstants.FileServerPort;
            PersonalData.BeginSending(requestId, trimmedAddress, text, isMms: true);
            return SendPersonalDataAsync(new Message.SendMms(
                requestId,
                trimmedAddress,
                text,
                staged.Token,
                staged.FileName,
                staged.MimeType,
                staged.SizeBytes,
                port));
        }
        catch
        {
            PersonalData.Fail("unavailable");
            return Task.CompletedTask;
        }
    }

    public Task DeleteSmsAsync(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
            return Task.CompletedTask;

        var requestId = Guid.NewGuid().ToString("D");
        PersonalData.BeginLoading();
        return SendPersonalDataAsync(new Message.SmsDelete(requestId, messageId));
    }

    public Task PlaceCallAsync(string number)
    {
        var dialable = PhoneNumberFormatting.DialableNumber(number);
        if (dialable.Length == 0) return Task.CompletedTask;
        var requestId = Guid.NewGuid().ToString("D");
        return SendBestEffortAsync(new Message.PlaceCall(requestId, dialable));
    }

    public Task SendCallActionAsync(string action)
    {
        if (action is not ("answer" or "decline" or "hang_up" or "mute" or "unmute"))
            return Task.CompletedTask;
        var requestId = Guid.NewGuid().ToString("D");
        return SendBestEffortAsync(new Message.CallAction(requestId, action));
    }

    private async Task SendPersonalDataAsync(Message message)
    {
        try
        {
            if (_router is not null && ActiveTransportId is not null)
            {
                await _router.SendLightAsync(message).ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        if (message is Message.SendMms mms)
        {
            _fileServer?.ReleaseStagedDownload(mms.RequestId);
            PersonalData.ApplySendResult(mms.RequestId, false, "Device is disconnected");
        }
        else if (message is Message.SendSms sms)
            PersonalData.ApplySendResult(sms.RequestId, false, "Device is disconnected");
        else
            PersonalData.Fail("Device is disconnected");
    }

    private bool TryHandlePersonalMessage(Message message, string? sourceTransportId = null)
    {
        switch (message)
        {
            case Message.ContactList list:
                PersonalData.ApplyContacts(list.RequestId, list.Contacts, list.Error);
                return true;

            case Message.ContactSaveResult saveRes:
                PersonalData.ApplyContactSaveResult(saveRes.RequestId, saveRes.ContactId, saveRes.Accepted, saveRes.Contact, saveRes.Error);
                if (saveRes.Accepted) _ = RequestContactsAsync();
                return true;

            case Message.ContactDeleteResult delRes:
                PersonalData.ApplyContactDelete(delRes.ContactId, delRes.Accepted, delRes.Error);
                if (delRes.Accepted) _ = RequestContactsAsync();
                return true;

            case Message.SmsThreads threads:
                var previous = PersonalData.SelectedThreadId;
                PersonalData.ApplyThreads(threads.RequestId, threads.Threads, threads.Error);
                if (PersonalData.IsReadingMessages && previous != PersonalData.SelectedThreadId &&
                    PersonalData.SelectedThread is { } selected)
                    _ = RequestSmsThreadAsync(selected);
                return true;

            case Message.SmsThread thread:
                PersonalData.ApplyThread(thread.RequestId, thread.ThreadId, thread.Address, thread.DisplayName, thread.Messages, thread.Error);
                return true;

            case Message.SendSmsResult sendRes:
                _fileServer?.ReleaseStagedDownload(sendRes.RequestId);
                PersonalData.ApplySendResult(sendRes.RequestId, sendRes.Accepted, sendRes.Error);
                if (sendRes.Accepted)
                {
                    _ = RequestSmsThreadsAsync();
                    if (PersonalData.IsReadingMessages && PersonalData.SelectedThread is { } sel)
                        _ = RequestSmsThreadAsync(sel);
                }
                return true;

            case Message.SmsChanged:
                if (IsConnected)
                {
                    _ = RequestSmsThreadsAsync();
                    if (PersonalData.IsReadingMessages && PersonalData.SelectedThread is { } openThread)
                        _ = RequestSmsThreadAsync(openThread);
                }
                return true;

            case Message.SmsDeleteResult smsDelRes:
                PersonalData.ApplySmsDelete(smsDelRes.MessageId, smsDelRes.Accepted, smsDelRes.Error);
                if (smsDelRes.Accepted)
                {
                    _ = RequestSmsThreadsAsync();
                    if (PersonalData.IsReadingMessages && PersonalData.SelectedThread is { } activeThread)
                        _ = RequestSmsThreadAsync(activeThread);
                }
                return true;

            case Message.CallState callState:
                if (sourceTransportId is not null && ActiveTransportId is not null &&
                    !string.Equals(sourceTransportId, ActiveTransportId, StringComparison.Ordinal))
                    return true;
                if (PersonalData.ApplyCall(callState.State, callState.PhoneNumber, callState.DisplayName, callState.StartedAt, callState.IsDoNotDisturbActive))
                {
                    CallStateChanged?.Invoke();
                }
                return true;

            case Message.CallActionResult callRes:
                if (!callRes.Accepted && !string.IsNullOrWhiteSpace(callRes.Error))
                {
                    FeedbackToastRequested?.Invoke(FormatCallActionError(callRes.Error));
                }
                return true;

            default:
                return false;
        }
    }

    private string FormatCallActionError(string code)
    {
        bool ru = Settings.Language == SkeinLink.Core.Settings.AppLanguage.Ru;
        return code switch
        {
            "feature_disabled" => ru
                ? "Включите этот раздел в настройках Skein Link на Android."
                : "Enable this section in Skein Link settings on Android.",
            "permission_required" => ru
                ? "Выдайте необходимое разрешение в настройках Skein Link на Android."
                : "Grant the required permission in Skein Link settings on Android.",
            _ => ru
                ? "Проверьте разрешения и соединение с Android."
                : "Check permissions and the connection to Android."
        };
    }
}
