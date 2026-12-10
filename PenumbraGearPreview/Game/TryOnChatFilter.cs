using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace PenumbraGearPreview.Game;

/// <summary>
/// Hides the system chat lines the game prints about items Gear Preview tries on,
/// so hovering through mods doesn't flood the chat log. Glamaholic does the same.
/// </summary>
internal sealed class TryOnChatFilter : IDisposable
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    private readonly Dictionary<uint, DateTime> recent = [];

    public TryOnChatFilter()
        => Plugin.Chat.ChatMessage += OnChat;

    /// <summary> Remember that we just tried this item on. </summary>
    public void Expect(uint itemId)
        => recent[itemId % 1_000_000] = DateTime.UtcNow;

    private void OnChat(IHandleableChatMessage message)
    {
        if (recent.Count == 0 || message.LogKind != XivChatType.SystemMessage)
            return;

        var now = DateTime.UtcNow;
        foreach (var stale in recent.Where(kvp => now - kvp.Value > Window).Select(kvp => kvp.Key).ToList())
            recent.Remove(stale);

        if (message.Message.Payloads.Any(p => p is ItemPayload item && recent.ContainsKey(item.ItemId % 1_000_000)))
            message.PreventOriginal();
    }

    public void Dispose()
        => Plugin.Chat.ChatMessage -= OnChat;
}
