namespace OpenVerse.Common;

public sealed record ServerStatus(string Version, DateTimeOffset Started, int Rooms, int? MaxRooms, bool Engine, long Memory);
