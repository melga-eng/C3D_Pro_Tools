using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil.DatabaseServices.Styles;
using ErrorStatus = Autodesk.AutoCAD.Runtime.ErrorStatus;

namespace C3DProTools.Features.Standards
{
    /// <summary>
    /// What a style looks like, for the style names tool: two styles with the same look give the same text. Everything the style
    /// files out (DBObject.DwgOut) counts, except what is not its look: its own name and description, who made or changed it and
    /// when, its own handle and owner, and the handles of the parts it owns (a label style's components): those parts count by
    /// their content instead. References to other objects (a text style, a block) count by handle: the same drawing, the same object.
    /// </summary>
    internal static class StyleLook
    {
        private const int MaxDepth = 6;

        /// <summary>The look as a hash, or null when the style or a part of it could not be read (then the review asks).</summary>
        public static string Of(Transaction tr, DBObject obj)
        {
            List<string> tokens = Tokens(tr, obj);
            if (tokens == null) return null;
            using (SHA256 sha = SHA256.Create())
                return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", tokens)))).ToLowerInvariant();
        }

        /// <summary>The filed values the look is made of, in order (for the drawing test's diff), or null when incomplete.</summary>
        public static List<string> Tokens(Transaction tr, DBObject obj)
        {
            if (obj == null) return null;
            List<string> tokens = new List<string>();
            return Add(tr, obj, tokens, new HashSet<ObjectId>(), 0) ? tokens : null;
        }

        private static bool Add(Transaction tr, DBObject obj, List<string> tokens, HashSet<ObjectId> seen, int depth)
        {
            if (!seen.Add(obj.ObjectId) || depth > MaxDepth) return depth <= MaxDepth;
            HashSet<string> skip = new HashSet<string>(StringComparer.Ordinal);
            if (obj is StyleBase style)
            {
                foreach (Func<string> get in new Func<string>[] { () => style.Name, () => style.Description, () => style.CreateBy,
                             () => style.ModifiedBy, () => style.DateCreated, () => style.DateModified })
                    try { string v = get(); if (!string.IsNullOrEmpty(v)) skip.Add(v); } catch (Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
            }
            else if (obj is SymbolTableRecord record && !string.IsNullOrEmpty(record.Name)) skip.Add(record.Name);
            // Multileader, table and multiline styles live in dictionaries: their name is a property of their own.
            else if (obj.GetType().GetProperty("Name")?.GetValue(obj) is string own && own.Length > 0) skip.Add(own);

            List<ObjectId> owned;
            using (LookFiler filer = new LookFiler(tokens, skip, obj.ObjectId, obj.OwnerId, obj is StyleBase))
            {
                try { obj.DwgOut(filer); }
                catch (Exception ex) { C3DProLogger.Warn($"Style names: {obj.GetType().Name} {obj.Handle} could not be read for its look", ex); return false; }
                owned = filer.Owned;
            }
            if (obj is LabelStyle label)
                foreach (LabelStyleComponentType kind in Enum.GetValues(typeof(LabelStyleComponentType)))
                {
                    try { foreach (ObjectId id in label.GetComponents(kind)) if (!owned.Contains(id)) owned.Add(id); }
                    catch (Exception probe) when (C3DProLogger.IsProbeFailure(probe)) { }
                }
            // A dimension style's family members ("NAME$0", "$2"...) are records of their own named after it: part of its look.
            if (depth == 0 && obj is DimStyleTableRecord dim)
            {
                DimStyleTable table = (DimStyleTable)tr.GetObject(dim.OwnerId, OpenMode.ForRead);
                foreach (ObjectId id in table)
                {
                    DimStyleTableRecord member = (DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (!member.Name.StartsWith(dim.Name + "$", StringComparison.OrdinalIgnoreCase)) continue;
                    tokens.Add("{family " + member.Name.Substring(dim.Name.Length));
                    if (!Add(tr, member, tokens, seen, depth + 1)) return false;
                    tokens.Add("}");
                }
            }
            foreach (ObjectId id in owned)
            {
                if (id.IsNull || id.IsErased || seen.Contains(id)) continue;
                // A child label style is a style of its own, compared on its own: not part of its parent's look.
                DBObject part;
                try { part = tr.GetObject(id, OpenMode.ForRead); }
                catch (Exception ex) { C3DProLogger.Warn($"Style names: part {id.Handle} of {obj.Handle} could not be opened", ex); return false; }
                if (part is LabelStyle && obj is LabelStyle) continue;
                tokens.Add("{" + part.GetType().Name);
                if (!Add(tr, part, tokens, seen, depth + 1)) return false;
                tokens.Add("}");
            }
            return true;
        }
    }

    /// <summary>A write-only filer that records the values of a style's look as text; see <see cref="StyleLook"/>.</summary>
    internal sealed class LookFiler : DwgFiler
    {
        private readonly List<string> _tokens;
        private readonly HashSet<string> _skip;
        private readonly ObjectId _self, _owner;
        private ErrorStatus _status = ErrorStatus.OK;
        private long _position;
        /// <summary>
        /// A Civil 3D style files a serial number near its start (after its version): two identical copies differ only there
        /// (checked on Test.dwg, 2026-12-02: 1 of 730 values, 0x80000D5D and 0x80000D5E). The first 32-bit value with the high
        /// bit set in the first values filed is that number and is left out; later ones (colours) count.
        /// </summary>
        private bool _serialPending;
        private const int SerialWindow = 8;

        public LookFiler(List<string> tokens, HashSet<string> skip, ObjectId self, ObjectId owner, bool civilStyle)
        {
            _tokens = tokens; _skip = skip; _self = self; _owner = owner; _serialPending = civilStyle;
        }

        private bool IsSerial(long value)
        {
            if (!_serialPending) return false;
            if (_position >= SerialWindow) { _serialPending = false; return false; }
            if ((value & 0x80000000L) == 0 || value > uint.MaxValue || value < int.MinValue) return false;
            _serialPending = false;
            _position++;
            return true;
        }

        /// <summary>
        /// A Civil 3D style starts with an information block, a count then (code, value) entries: its name, description, the
        /// name it was first made with ("New Style"), and its creation and change dates as 8-byte values. None of it is the look,
        /// and copies differ there (checked on the FCC model 048499, 2026-12-02: JCB_No Rules and KSIA_No Rules differed only
        /// there). An entry is left out only when its code is followed by a value of the kind that code holds; the count is
        /// written as "(count)" because a left-out entry changes it.
        /// </summary>
        private static readonly Dictionary<long, string> InfoCodes = new Dictionary<long, string>
        {
            [67113056] = "s", [67112968] = "s", [67112976] = "s", [369102879] = "ys", [369102878] = "ys"
        };
        private long _pendingCode = -1;
        private bool _countMarked;

        /// <summary>True when this value is the value of an information entry (then neither it nor its code is recorded).</summary>
        private bool InfoValue(string kind, byte[] bytes = null)
        {
            if (_pendingCode < 0) return false;
            string want = InfoCodes[_pendingCode];
            long code = _pendingCode;
            _pendingCode = -1;
            if (kind == want && (kind != "ys" || bytes?.Length == 8)) { _position++; return true; }
            T("i", code.ToString(CultureInfo.InvariantCulture));   // not an entry after all: the code was a value
            return false;
        }

        private bool InfoCode(long value)
        {
            if (!InfoCodes.ContainsKey(value)) return false;
            if (_pendingCode >= 0) T("i", _pendingCode.ToString(CultureInfo.InvariantCulture));
            if (!_countMarked && _tokens.Count > 0 && _tokens[_tokens.Count - 1].StartsWith("i:", StringComparison.Ordinal))
            {
                _tokens[_tokens.Count - 1] = "i:(count)";
                _countMarked = true;
            }
            _pendingCode = value;
            _position++;
            return true;
        }

        /// <summary>The parts the object owns, compared by their content.</summary>
        public List<ObjectId> Owned { get; } = new List<ObjectId>();

        private void T(string kind, string value)
        {
            if (_pendingCode >= 0) { long c = _pendingCode; _pendingCode = -1; _tokens.Add("i:" + c.ToString(CultureInfo.InvariantCulture)); }
            _tokens.Add(kind + ":" + value);
            _position++;
        }
        private static string D(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        private void Id(string kind, ObjectId id)
        {
            if (id == _self || id == _owner) { T(kind, "self"); return; }
            T(kind, id.IsNull ? "0" : id.Handle.ToString());
        }

        public override ErrorStatus FilerStatus { get => _status; set => _status = value; }
        public override FilerType FilerType => FilerType.CopyFiler;
        public override long Position => _position;
        public override void ResetFilerStatus() => _status = ErrorStatus.OK;
        public override void Seek(long offset, int method) { }

        public override void WriteAddress(IntPtr value) { }
        public override void WriteBinaryChunk(byte[] chunk) => T("bin", Convert.ToBase64String(chunk ?? Array.Empty<byte>()));
        public override void WriteBoolean(bool value) => T("b", value ? "1" : "0");
        public override void WriteByte(byte value) => T("y", value.ToString(CultureInfo.InvariantCulture));
        public override void WriteBytes(byte[] value) { if (!InfoValue("ys", value)) T("ys", Convert.ToBase64String(value ?? Array.Empty<byte>())); }
        public override void WriteDouble(double value) => T("d", D(value));
        public override void WriteHandle(Handle handle) => T("h", "self");
        public override void WriteHardOwnershipId(ObjectId value) { if (!value.IsNull) Owned.Add(value); T("ho", value.IsNull ? "0" : "part"); }
        public override void WriteHardPointerId(ObjectId value) => Id("hp", value);
        public override void WriteInt16(short value) => T("i", value.ToString(CultureInfo.InvariantCulture));
        public override void WriteInt32(int value)
        {
            if (InfoValue("i")) return;
            if (!IsSerial(value < 0 ? (uint)value : value) && !InfoCode(value)) T("i", value.ToString(CultureInfo.InvariantCulture));
        }
        public override void WriteInt64(long value) => T("i", value.ToString(CultureInfo.InvariantCulture));
        public override void WritePoint2d(Point2d value) => T("p2", D(value.X) + "," + D(value.Y));
        public override void WritePoint3d(Point3d value) => T("p3", D(value.X) + "," + D(value.Y) + "," + D(value.Z));
        public override void WriteScale3d(Scale3d value) => T("s3", D(value.X) + "," + D(value.Y) + "," + D(value.Z));
        public override void WriteSoftOwnershipId(ObjectId value) { if (!value.IsNull) Owned.Add(value); T("so", value.IsNull ? "0" : "part"); }
        public override void WriteSoftPointerId(ObjectId value) => Id("sp", value);
        public override void WriteString(string value) { if (!InfoValue("s")) T("s", value != null && _skip.Contains(value) ? "(name)" : value ?? ""); }
        public override void WriteUInt16(ushort value) => T("i", value.ToString(CultureInfo.InvariantCulture));
        public override void WriteUInt32(uint value)
        {
            if (InfoValue("i")) return;
            if (!IsSerial(value) && !InfoCode(value)) T("i", value.ToString(CultureInfo.InvariantCulture));
        }
        public override void WriteUInt64(ulong value) => T("i", value.ToString(CultureInfo.InvariantCulture));
        public override void WriteVector2d(Vector2d value) => T("v2", D(value.X) + "," + D(value.Y));
        public override void WriteVector3d(Vector3d value) => T("v3", D(value.X) + "," + D(value.Y) + "," + D(value.Z));

        private static InvalidDataException NoReads() => new InvalidDataException("The look filer only writes.");
        public override IntPtr ReadAddress() => throw NoReads();
        public override byte[] ReadBinaryChunk() => throw NoReads();
        public override bool ReadBoolean() => throw NoReads();
        public override byte ReadByte() => throw NoReads();
        public override void ReadBytes(byte[] value) => throw NoReads();
        public override double ReadDouble() => throw NoReads();
        public override Handle ReadHandle() => throw NoReads();
        public override ObjectId ReadHardOwnershipId() => throw NoReads();
        public override ObjectId ReadHardPointerId() => throw NoReads();
        public override short ReadInt16() => throw NoReads();
        public override int ReadInt32() => throw NoReads();
        public override long ReadInt64() => throw NoReads();
        public override Point2d ReadPoint2d() => throw NoReads();
        public override Point3d ReadPoint3d() => throw NoReads();
        public override Scale3d ReadScale3d() => throw NoReads();
        public override ObjectId ReadSoftOwnershipId() => throw NoReads();
        public override ObjectId ReadSoftPointerId() => throw NoReads();
        public override string ReadString() => throw NoReads();
        public override ushort ReadUInt16() => throw NoReads();
        public override uint ReadUInt32() => throw NoReads();
        public override ulong ReadUInt64() => throw NoReads();
        public override Vector2d ReadVector2d() => throw NoReads();
        public override Vector3d ReadVector3d() => throw NoReads();
    }
}
