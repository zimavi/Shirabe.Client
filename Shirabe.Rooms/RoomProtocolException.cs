namespace Shirabe.Rooms;

/// <summary>The other side sent something this protocol does not allow. The connection must be dropped.</summary>
public sealed class RoomProtocolException(string message, Exception? inner = null) : Exception(message, inner);