using System;
using System.Collections.Generic;
using System.Text;

namespace EnhancedWeldersGrinders
{
    // Shared with the world UI mod and optional client. Never carries inventories, player IDs or build requests.
    // Explicit array encoding preserves the v1/v2 format inside the game's restricted mod compiler.
    internal static class ToolProtocol
    {
        public const ushort Channel = 41792;
        public const byte Version = 2;
        public const int MaximumPacketBytes = 48 * 1024;
        public const int MaximumTargets = 64;
        public const int MaximumNearby = 128;
        public const int MaximumGroupTools = 32;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        public static byte[] Encode(ToolRequest request, byte wireVersion = Version)
        {
            CheckVersion(wireVersion);
            var writer = new PacketWriter(512);
            writer.Byte(wireVersion); writer.Byte(0); writer.Int64(request.RequestId);
            writer.Text(request.Action, 12); writer.Int64(request.ToolId);
            if (wireVersion >= 2) WriteMembers(writer, request.ToolIds, request.ToolId);
            else if (request.ToolIds.Count != 0) throw new ToolProtocolException("Group requests need protocol version 2.");
            writer.Text(request.TargetKey, 400); writer.Int32(request.Direction); writer.Int64(request.Revision);
            return writer.Finish();
        }

        public static ToolRequest DecodeRequest(byte[] bytes)
        {
            var reader = new PacketReader(bytes);
            byte version = Header(reader, 0);
            var request = new ToolRequest { RequestId = reader.Int64(), Action = reader.Text(12),
                ToolId = reader.Int64(), WireVersion = version };
            if (version >= 2) ReadMembers(reader, request.ToolIds, request.ToolId);
            request.TargetKey = reader.Text(400); request.Direction = reader.Int32(); request.Revision = reader.Int64();
            if (request.RequestId <= 0 || request.Revision < 0) throw new ToolProtocolException("Invalid request identity.");
            if (request.Action != "status" && request.Action != "move" && request.Action != "reset" && request.Action != "nearby" &&
                request.Action != "ignore" && request.Action != "allow" && request.Action != "color")
                throw new ToolProtocolException("Unknown action.");
            if (request.Action != "nearby" && request.ToolId == 0) throw new ToolProtocolException("A tool is required.");
            if (request.Action == "nearby" && request.ToolIds.Count != 0) throw new ToolProtocolException("Nearby requests cannot contain a group.");
            if (request.Action == "move" && (request.TargetKey.Length == 0 ||
                (request.Direction != -1 && request.Direction != 1 && request.Direction != int.MinValue)))
                throw new ToolProtocolException("Invalid queue move.");
            if ((request.Action == "ignore" || request.Action == "allow") && request.TargetKey.Length == 0)
                throw new ToolProtocolException("A filter target is required.");
            if (request.Action == "color" && (request.Direction < 0 || request.Direction > 2 ||
                (request.Direction != 0 && request.TargetKey.Length == 0))) throw new ToolProtocolException("Invalid paint filter.");
            reader.Complete();
            return request;
        }

        public static byte[] Encode(ToolSnapshot snapshot, byte wireVersion = Version)
        {
            CheckVersion(wireVersion);
            var writer = new PacketWriter(4096);
            writer.Byte(wireVersion); writer.Byte(1); writer.Int64(snapshot.RequestId); writer.Int64(snapshot.ToolId);
            if (wireVersion >= 2) WriteMembers(writer, snapshot.ToolIds, snapshot.ToolId);
            else if (snapshot.ToolIds.Count != 0) throw new ToolProtocolException("Group replies need protocol version 2.");
            writer.Text(snapshot.Error, 320); writer.Text(snapshot.Name, 160); writer.Text(snapshot.Status, 160);
            writer.Text(snapshot.Current, 320); writer.Text(snapshot.Waiting, 640); writer.Text(snapshot.PolicySummary, 640);
            writer.Boolean(snapshot.Working); writer.Boolean(snapshot.Managed); writer.Single(snapshot.Radius);
            writer.Double(snapshot.CenterX); writer.Double(snapshot.CenterY); writer.Double(snapshot.CenterZ); writer.Int64(snapshot.Revision);
            int countPosition = writer.Position; writer.Byte(0);
            int targets = 0;
            for (int i = 0; i < Math.Min(MaximumTargets, snapshot.Targets.Count); i++)
            {
                var target = snapshot.Targets[i];
                byte[] key = TextBytes(target.Key, 400), name = TextBytes(target.Name, 160), detail = TextBytes(target.Detail, 320);
                int rowLength = 2 + key.Length + 2 + name.Length + 2 + detail.Length + 4;
                // Keep whole rows and reserve every nearby state. Checking first matches the old row rollback.
                if (writer.Position + rowLength > MaximumPacketBytes - 1 - MaximumNearby * 10) break;
                writer.TextBytes(key); writer.TextBytes(name); writer.TextBytes(detail); writer.Int32(target.Priority);
                targets++;
            }
            writer.PatchByte(countPosition, (byte)targets);
            int nearby = Math.Min(MaximumNearby, snapshot.Nearby.Count); writer.Byte((byte)nearby);
            for (int i = 0; i < nearby; i++)
            { var tool = snapshot.Nearby[i]; writer.Int64(tool.ToolId); writer.Boolean(tool.Working); writer.Boolean(tool.Managed); }
            return writer.Finish();
        }

        public static ToolSnapshot DecodeSnapshot(byte[] bytes)
        {
            var reader = new PacketReader(bytes);
            byte version = Header(reader, 1);
            var snapshot = new ToolSnapshot { RequestId = reader.Int64(), ToolId = reader.Int64() };
            if (version >= 2) ReadMembers(reader, snapshot.ToolIds, snapshot.ToolId);
            snapshot.Error = reader.Text(320); snapshot.Name = reader.Text(160); snapshot.Status = reader.Text(160);
            snapshot.Current = reader.Text(320); snapshot.Waiting = reader.Text(640); snapshot.PolicySummary = reader.Text(640);
            snapshot.Working = reader.Boolean(); snapshot.Managed = reader.Boolean();
            snapshot.Radius = reader.Single(); snapshot.CenterX = reader.Double(); snapshot.CenterY = reader.Double(); snapshot.CenterZ = reader.Double(); snapshot.Revision = reader.Int64();
            if (float.IsNaN(snapshot.Radius) || float.IsInfinity(snapshot.Radius) || snapshot.Radius < 0 ||
                !Finite(snapshot.CenterX) || !Finite(snapshot.CenterY) || !Finite(snapshot.CenterZ))
                throw new ToolProtocolException("Invalid reach geometry.");
            int targets = reader.Byte(); if (targets > MaximumTargets) throw new ToolProtocolException("Too many queue entries.");
            for (int i = 0; i < targets; i++) snapshot.Targets.Add(new ToolTarget { Key = reader.Text(400),
                Name = reader.Text(160), Detail = reader.Text(320), Priority = reader.Int32() });
            int nearby = reader.Byte(); if (nearby > MaximumNearby) throw new ToolProtocolException("Too many visual states.");
            for (int i = 0; i < nearby; i++) snapshot.Nearby.Add(new ToolVisualState { ToolId = reader.Int64(),
                Working = reader.Boolean(), Managed = reader.Boolean() });
            reader.Complete();
            return snapshot;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static byte Header(PacketReader reader, byte kind)
        {
            byte version = reader.Byte(); CheckVersion(version);
            if (reader.Byte() != kind) throw new ToolProtocolException("Unsupported tool protocol.");
            return version;
        }
        private static void CheckVersion(byte version)
        { if (version != 1 && version != Version) throw new ToolProtocolException("Unsupported tool protocol."); }
        private static void WriteMembers(PacketWriter writer, IList<long> members, long anchor)
        {
            ValidateMembers(members, anchor);
            writer.Byte((byte)members.Count);
            for (int i = 0; i < members.Count; i++) writer.Int64(members[i]);
        }
        private static void ReadMembers(PacketReader reader, IList<long> members, long anchor)
        {
            int count = reader.Byte();
            if (count > MaximumGroupTools) throw new ToolProtocolException("Too many selected tools.");
            for (int i = 0; i < count; i++) members.Add(reader.Int64());
            ValidateMembers(members, anchor);
        }
        private static void ValidateMembers(IList<long> members, long anchor)
        {
            if (members.Count > MaximumGroupTools) throw new ToolProtocolException("Too many selected tools.");
            if (members.Count == 0) return;
            var unique = new HashSet<long>();
            for (int i = 0; i < members.Count; i++)
                if (members[i] == 0 || !unique.Add(members[i])) throw new ToolProtocolException("Invalid selected tools.");
            if (!unique.Contains(anchor)) throw new ToolProtocolException("The primary tool must belong to the selection.");
        }
        private static byte[] TextBytes(string value, int maximum)
        {
            value = value ?? string.Empty;
            if (value.Length > maximum)
            {
                int length = maximum;
                if (char.IsHighSurrogate(value[length - 1])) length--;
                value = value.Substring(0, length);
            }
            return Utf8.GetBytes(value);
        }

        private sealed class PacketWriter
        {
            private byte[] buffer;
            public int Position { get; private set; }

            public PacketWriter(int capacity) { buffer = new byte[capacity]; }
            private void Reserve(int count)
            {
                if (count < 0 || count > MaximumPacketBytes - Position) throw new ToolProtocolException("Packet is too large.");
                int required = Position + count;
                if (required <= buffer.Length) return;
                var expanded = new byte[Math.Min(MaximumPacketBytes, Math.Max(required, buffer.Length * 2))];
                Array.Copy(buffer, 0, expanded, 0, Position); buffer = expanded;
            }
            public void Byte(byte value) { Reserve(1); buffer[Position++] = value; }
            public void Boolean(bool value) { Byte(value ? (byte)1 : (byte)0); }
            public void Int32(int value)
            {
                Reserve(4); uint bits = unchecked((uint)value);
                for (int i = 0; i < 4; i++) { buffer[Position++] = (byte)bits; bits >>= 8; }
            }
            public void Int64(long value)
            {
                Reserve(8); ulong bits = unchecked((ulong)value);
                for (int i = 0; i < 8; i++) { buffer[Position++] = (byte)bits; bits >>= 8; }
            }
            private void NumberBytes(byte[] bytes)
            {
                Reserve(bytes.Length);
                for (int i = 0; i < bytes.Length; i++) buffer[Position++] = bytes[BitConverter.IsLittleEndian ? i : bytes.Length - 1 - i];
            }
            public void Single(float value) { NumberBytes(BitConverter.GetBytes(value)); }
            public void Double(double value) { NumberBytes(BitConverter.GetBytes(value)); }
            public void Text(string value, int maximum) { TextBytes(ToolProtocol.TextBytes(value, maximum)); }
            public void TextBytes(byte[] bytes)
            {
                Reserve(2 + bytes.Length);
                buffer[Position++] = (byte)bytes.Length; buffer[Position++] = (byte)(bytes.Length >> 8);
                Array.Copy(bytes, 0, buffer, Position, bytes.Length); Position += bytes.Length;
            }
            public void PatchByte(int index, byte value)
            {
                if (index < 0 || index >= Position) throw new ToolProtocolException("Invalid packet position.");
                buffer[index] = value;
            }
            public byte[] Finish()
            { var result = new byte[Position]; Array.Copy(buffer, 0, result, 0, Position); return result; }
        }

        private sealed class PacketReader
        {
            private readonly byte[] buffer;
            private int position;

            public PacketReader(byte[] bytes)
            {
                if (bytes == null || bytes.Length < 2 || bytes.Length > MaximumPacketBytes) throw new ToolProtocolException("Packet size rejected.");
                buffer = bytes;
            }
            private void Require(int count)
            { if (count < 0 || count > buffer.Length - position) throw new ToolProtocolException("Truncated tool packet."); }
            public byte Byte() { Require(1); return buffer[position++]; }
            public bool Boolean() { return Byte() != 0; }
            public int Int32()
            {
                Require(4); uint value = 0;
                for (int i = 0; i < 4; i++) value |= (uint)buffer[position++] << (i * 8);
                return unchecked((int)value);
            }
            public long Int64()
            {
                Require(8); ulong value = 0;
                for (int i = 0; i < 8; i++) value |= (ulong)buffer[position++] << (i * 8);
                return unchecked((long)value);
            }
            private byte[] NumberBytes(int count)
            {
                Require(count); var bytes = new byte[count];
                for (int i = 0; i < count; i++) bytes[BitConverter.IsLittleEndian ? i : count - 1 - i] = buffer[position++];
                return bytes;
            }
            public float Single() { return BitConverter.ToSingle(NumberBytes(4), 0); }
            public double Double() { return BitConverter.ToDouble(NumberBytes(8), 0); }
            public string Text(int maximum)
            {
                Require(2); int count = buffer[position] | (buffer[position + 1] << 8); position += 2;
                if (count > maximum * 4) throw new ToolProtocolException("Text size rejected.");
                Require(count); string value = Utf8.GetString(buffer, position, count); position += count;
                if (value.Length > maximum) throw new ToolProtocolException("Text is too long.");
                return value;
            }
            public void Complete()
            { if (position != buffer.Length) throw new ToolProtocolException("Unexpected packet content."); }
        }
    }

    internal sealed class ToolProtocolException : ArgumentException
    {
        public ToolProtocolException(string message) : base(message) { }
    }

    internal sealed class ToolRequest
    {
        public long RequestId;
        public string Action = "status";
        public long ToolId;
        public byte WireVersion = ToolProtocol.Version;
        public readonly List<long> ToolIds = new List<long>();
        public string TargetKey = string.Empty;
        public int Direction;
        public long Revision;
    }
    internal sealed class ToolSnapshot
    {
        public long RequestId, ToolId, Revision;
        public readonly List<long> ToolIds = new List<long>();
        public string Error = string.Empty, Name = string.Empty, Status = string.Empty, Current = string.Empty, Waiting = string.Empty, PolicySummary = string.Empty;
        public bool Working, Managed;
        public float Radius;
        public double CenterX, CenterY, CenterZ;
        public readonly List<ToolTarget> Targets = new List<ToolTarget>();
        public readonly List<ToolVisualState> Nearby = new List<ToolVisualState>();
    }
    internal sealed class ToolTarget
    {
        public string Key = string.Empty, Name = string.Empty, Detail = string.Empty;
        public int Priority;
    }
    internal sealed class ToolVisualState
    {
        public long ToolId;
        public bool Working, Managed;
    }
}
