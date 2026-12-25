using Google.Protobuf;
using Ro3Emu.Server.Net;

namespace Ro3Emu.Server.Game.Bots;

/// <summary>
/// The game transport of an in-process player (Ro3Emu:SoloWorld:Bots): no socket and no client, so the session is shown
/// to players but nothing is ever serialized or sent to it (<see cref="GameSession.ReceivesMessages"/>); its brain only hears
/// which messages it would have got (<see cref="Heard"/>).
/// </summary>
public sealed class BotChannel : IGameChannel
{
    public bool AcceptsOutbound => false;
    public string Remote => "bot";
    public System.Net.IPAddress? LocalAddress => null;
    public Diagnostics.ConnectionMetrics? Metrics => null;
    public bool PeerClosed => false;
    public bool Encrypted => true;
    public object? Session { get; set; }

    /// <summary>What the bot's brain does with a message its client would have shown (BotBrain.Social); null: nothing.</summary>
    internal Action<uint, IMessage>? Heard { get; set; }

    public Task SendAsync(ushort index, IMessage message) => Task.CompletedTask;
    public Task SendFrameAsync(byte[] frame) => Task.CompletedTask;
    public void Abort() { }
    public void AbortAfterFlush() { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
