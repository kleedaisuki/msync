#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

public sealed class StartupPackTask : Task
{
    private const ulong Magic = 0x315452415453534D;
    private const string SectionName = ".msync.startup";
    private const int HeaderBytes = 40;
    private const int ImageAlignment = 4096;
    private const int HydrationHeaderBytes = 8;

    public string NativeObject { get; set; } = "";
    public string AssemblyOutput { get; set; } = "";
    public string Executable { get; set; } = "";
    public string ReceiptOutput { get; set; } = "";
    [Output] public long HydratedBytes { get; private set; }
    [Output] public long PointerSites { get; private set; }
    [Output] public long StreamCommands { get; private set; }

    public override bool Execute()
    {
        string file = Executable.Length != 0 ? Executable : NativeObject;
        try
        {
            if (Executable.Length != 0)
            {
                Require(NativeObject.Length == 0 && AssemblyOutput.Length == 0,
                    "Packing accepts Executable only, not reserve inputs.");
                Pack();
            }
            else
            {
                Require(NativeObject.Length != 0 && AssemblyOutput.Length != 0,
                    "Reservation requires NativeObject and AssemblyOutput.");
                Reserve();
            }
            return true;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException
            || error is InvalidDataException || error is OverflowException || error is ArgumentException)
        {
            Log.LogError(null, Executable.Length == 0 ? "MSYNCSTARTUP001" : "MSYNCSTARTUP002",
                null, file, 0, 0, 0, 0, error.Message);
            return false;
        }
    }

    private void Reserve()
    {
        Elf elf = new Elf(File.ReadAllBytes(NativeObject));
        Require(elf.Type == 1, "Reservation input must be an ELF relocatable object.");
        Section hydrated = elf.Find(".hydrated");
        Require(hydrated.Kind == 8 && hydrated.Size != 0, "Native object requires a nonempty NOBITS .hydrated section.");
        int bytes = Index(hydrated.Size);
        int words = BitmapWords(bytes);
        string marker = elf.Machine == 183 ? "%" : "@";
        StringBuilder text = new StringBuilder();
        text.Append(".section ").Append(SectionName).Append(", \"a\", ").Append(marker).Append("progbits\n.p2align 12\n");
        EmitSymbol(text, "msync_startup_header", marker, ".quad 0, " + bytes.ToString(CultureInfo.InvariantCulture)
            + ", " + words.ToString(CultureInfo.InvariantCulture) + ", 0, 0\n", HeaderBytes);
        EmitSymbol(text, "msync_startup_bitmap", marker, ".zero " + (words * 8).ToString(CultureInfo.InvariantCulture) + "\n", words * 8);
        text.Append(".p2align 12\n");
        EmitSymbol(text, "msync_startup_image", marker, ".zero " + bytes.ToString(CultureInfo.InvariantCulture) + "\n", bytes);
        text.Append(".section .note.GNU-stack, \"\", ").Append(marker).Append("progbits\n");
        WriteChanged(AssemblyOutput, Encoding.UTF8.GetBytes(text.ToString()));
        HydratedBytes = bytes;
        Log.LogMessage(MessageImportance.Low, "Startup reserve: {0} hydrated bytes, {1} bitmap words, ELF machine {2}.", bytes, words, elf.Machine);
    }

    private static void EmitSymbol(StringBuilder text, string name, string marker, string body, int size)
    {
        text.Append(".globl ").Append(name).Append("\n.hidden ").Append(name)
            .Append("\n.type ").Append(name).Append(", ").Append(marker).Append("object\n")
            .Append(name).Append(":\n").Append(body).Append(".size ").Append(name).Append(", ")
            .Append(size.ToString(CultureInfo.InvariantCulture)).Append('\n');
    }

    private void Pack()
    {
        byte[] binary = File.ReadAllBytes(Executable);
        Elf elf = new Elf(binary);
        Require(elf.Type == 3, "Packing requires a position-independent ELF executable.");
        Section reserve = elf.Find(SectionName);
        Require(reserve.Kind == 1 && (reserve.Flags & 3) == 2, "Startup reservation must be allocatable read-only PROGBITS.");
        int header = elf.Data(reserve.Offset, HeaderBytes);
        ulong stamp = elf.U64(header);
        Require(stamp == 0 || stamp == Magic, "Startup reservation has an unknown format marker.");
        int bytes = Index(elf.U64(header + 8));
        int words = Index(elf.U64(header + 16));
        Require(bytes != 0 && words == BitmapWords(bytes), "Startup reservation byte/bitmap sizes disagree.");
        int bitmap = checked(header + HeaderBytes);
        int image = checked(header + Align(checked(HeaderBytes + words * 8), ImageAlignment));
        Require((ulong)(image - header) + (ulong)bytes <= reserve.Size, "Startup reservation is smaller than the hydrated image.");
        elf.Data((ulong)bitmap, checked(words * 8));
        elf.Data((ulong)image, bytes);
        Section hydrated = elf.Find(".hydrated");
        Require(hydrated.Kind == 8 && hydrated.Size == (ulong)bytes, "Linked anonymous .hydrated does not match the reservation.");
        Range data = elf.HydrationData();
        ulong destination = elf.AddSigned(data.Address, elf.I32(data.Offset));
        Require(destination == hydrated.Address, "Hydration destination does not begin at .hydrated.");
        Decoder decoder = new Decoder(elf, data, destination, bytes, words);
        decoder.Run();
        if (stamp == Magic)
            Require(elf.U64(header + 24) == (ulong)decoder.PointerSites && elf.U64(header + 32) == (ulong)decoder.Commands
                && Matches(binary, image, decoder.Image) && Matches(binary, bitmap, decoder.Bitmap),
                "Previously packed startup data does not match the compiler-produced hydration stream.");
        else
        {
            Require(Zero(binary, image, bytes) && Zero(binary, bitmap, words * 8)
                && elf.U64(header + 24) == 0 && elf.U64(header + 32) == 0,
                "Unpacked reservation contains unexpected nonzero payload.");
            Buffer.BlockCopy(decoder.Image, 0, binary, image, bytes);
            Buffer.BlockCopy(decoder.Bitmap, 0, binary, bitmap, decoder.Bitmap.Length);
            Store64(binary, header, Magic);
            Store64(binary, header + 24, (ulong)decoder.PointerSites);
            Store64(binary, header + 32, (ulong)decoder.Commands);
            PatchExecutable(Executable, binary, header, checked(image + bytes - header));
        }
        HydratedBytes = bytes;
        PointerSites = decoder.PointerSites;
        StreamCommands = decoder.Commands;
        string digest;
        using (SHA256 hash = SHA256.Create())
            digest = BitConverter.ToString(hash.ComputeHash(binary)).Replace("-", "").ToLowerInvariant();
        if (ReceiptOutput.Length != 0)
        {
            string receipt = "{\n  \"format\": \"MSSTART1\",\n  \"hydrated_bytes\": " + bytes.ToString(CultureInfo.InvariantCulture)
                + ",\n  \"bitmap_words\": " + words.ToString(CultureInfo.InvariantCulture)
                + ",\n  \"pointer_sites\": " + PointerSites.ToString(CultureInfo.InvariantCulture)
                + ",\n  \"stream_commands\": " + StreamCommands.ToString(CultureInfo.InvariantCulture)
                + ",\n  \"stream_bytes\": " + decoder.StreamBytes.ToString(CultureInfo.InvariantCulture)
                + ",\n  \"fixup_table_entries\": " + decoder.FixupEntries.ToString(CultureInfo.InvariantCulture)
                + ",\n  \"machine\": " + elf.Machine.ToString(CultureInfo.InvariantCulture)
                + ",\n  \"elf_sha256\": \"" + digest + "\"\n}\n";
            WriteChanged(ReceiptOutput, Encoding.UTF8.GetBytes(receipt));
        }
        Log.LogMessage(MessageImportance.High, "Startup pack: {0} hydrated bytes, {1} pointer sites, {2} commands in {3} stream bytes, {4} fixup entries, SHA256 {5}.",
            bytes, PointerSites, StreamCommands, decoder.StreamBytes, decoder.FixupEntries, digest);
    }

    // The .NET 11 producer reports the entire symbol in ReadyToRun and puts the command end in the symbol header.
    // https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/DehydratedDataNode.cs
    private sealed class Decoder
    {
        private readonly Elf elf;
        private readonly Range data;
        private readonly ulong destination;
        private readonly int streamEnd;
        private int current;
        private int written;
        public readonly byte[] Image;
        public readonly byte[] Bitmap;
        public readonly int StreamBytes;
        public readonly int FixupEntries;
        public long PointerSites;
        public long Commands;

        public Decoder(Elf elf, Range data, ulong destination, int bytes, int words)
        {
            this.elf = elf;
            this.data = data;
            this.destination = destination;
            StreamBytes = elf.I32(data.Offset + 4);
            Require(StreamBytes >= HydrationHeaderBytes && StreamBytes <= data.Length,
                ".NET 11 hydration stream length is outside its ReadyToRun symbol.");
            int tableBytes = data.Length - StreamBytes;
            Require(tableBytes % 4 == 0, ".NET 11 hydration fixup table is not composed of 32-bit entries.");
            FixupEntries = tableBytes / 4;
            streamEnd = checked(data.Offset + StreamBytes);
            current = checked(data.Offset + HydrationHeaderBytes);
            Image = new byte[bytes];
            Bitmap = new byte[checked(words * 8)];
        }

        public void Run()
        {
            while (current < streamEnd)
                Command();
            Require(current == streamEnd && written == Image.Length,
                "Hydration command stream does not exactly fill its declared anonymous destination.");
        }

        private void Command()
        {
            int packet = elf.Bytes[current++];
            int code = packet & 7;
            int payload = packet >> 3;
            Require(code <= 5, "Unknown hydration opcode " + code.ToString(CultureInfo.InvariantCulture) + ".");
            if (payload > 28)
            {
                int count = payload - 28;
                Input(count);
                payload = 0;
                for (int i = 0; i < count; ++i)
                    payload |= elf.Bytes[current++] << (i * 8);
                payload += 28;
            }
            ++Commands;
            if (code < 2)
            {
                Output(payload);
                if (code == 0)
                {
                    Input(payload);
                    Buffer.BlockCopy(elf.Bytes, current, Image, written, payload);
                    current += payload;
                }
                written += payload;
                return;
            }
            int width = (code & 1) != 0 ? 8 : 4;
            int copies = code <= 3 ? 1 : payload;
            Output(checked(width * copies));
            if (code <= 3)
            {
                Require(payload < FixupEntries, "Hydration relocation index is outside the .NET 11 fixup table.");
                int offset = checked(streamEnd + payload * 4);
                ulong address = checked(data.Address + (ulong)(offset - data.Offset));
                Relocate(code, address, offset);
                return;
            }
            Input(checked(copies * 4));
            for (int i = 0; i < copies; ++i)
            {
                ulong address = checked(data.Address + (ulong)(current - data.Offset));
                Relocate(code, address, current);
                current += 4;
            }
        }

        private void Relocate(int code, ulong source, int offset)
        {
            ulong target = elf.AddSigned(source, elf.I32(offset));
            ulong slot = checked(destination + (ulong)written);
            if ((code & 1) != 0)
            {
                Require((slot & 7) == 0, "Absolute hydration pointer is not word-aligned.");
                int bit = written / 8;
                Bitmap[bit / 8] |= (byte)(1 << (bit % 8));
                Store64(Image, written, unchecked(target - slot));
                ++PointerSites;
                written += 8;
            }
            else
            {
                long delta = checked((long)target - (long)slot);
                Require(delta >= int.MinValue && delta <= int.MaxValue, "Relative hydration pointer exceeds signed 32-bit range.");
                Store32(Image, written, unchecked((uint)(int)delta));
                written += 4;
            }
        }

        private void Input(int count)
        {
            Require(count >= 0 && count <= streamEnd - current, "Hydration operand extends beyond its command stream.");
        }

        private void Output(int count)
        {
            Require(count >= 0 && count <= Image.Length - written, "Hydration command exceeds its anonymous destination.");
        }
    }

    private sealed class Elf
    {
        public readonly byte[] Bytes;
        public readonly int Type;
        public readonly int Machine;
        private readonly List<Section> sections = new List<Section>();
        private readonly Dictionary<ulong, ulong> relative = new Dictionary<ulong, ulong>();

        public Elf(byte[] bytes)
        {
            Bytes = bytes;
            Data(0, 64);
            Require(bytes[0] == 127 && bytes[1] == 'E' && bytes[2] == 'L' && bytes[3] == 'F'
                && bytes[4] == 2 && bytes[5] == 1 && bytes[6] == 1, "Expected ELF64 little-endian version 1.");
            Type = U16(16);
            Machine = U16(18);
            Require(Machine == 62 || Machine == 183, "Startup packing supports Linux x64 and arm64 ELF machines.");
            Require(U32(20) == 1 && U16(58) >= 64, "Unsupported ELF section-header format.");
            ulong start = U64(40);
            int stride = U16(58);
            int zero = Data(start, stride);
            int count = U16(60);
            if (count == 0) count = Index(U64(zero + 32));
            int strings = U16(62);
            if (strings == 65535) strings = Index(U32(zero + 40));
            Require(count > 0 && strings < count, "ELF section-name index is invalid.");
            Data(start, checked(count * stride));
            int names = Data(checked(start + (ulong)(strings * stride)), stride);
            ulong stringsOffset = U64(names + 24);
            int stringsSize = Index(U64(names + 32));
            Data(stringsOffset, stringsSize);
            for (int i = 0; i < count; ++i)
            {
                int at = checked((int)start + i * stride);
                sections.Add(new Section(Text(stringsOffset, stringsSize, U32(at)), U32(at + 4), U64(at + 8),
                    U64(at + 16), U64(at + 24), U64(at + 32), U64(at + 56)));
            }
            if (Type == 3) ReadRelativeRelocations();
        }

        public Section Find(string name)
        {
            Section? found = null;
            foreach (Section section in sections)
            {
                if (section.Name != name) continue;
                Require(found == null, "Duplicate ELF section " + name + ".");
                found = section;
            }
            Require(found != null, "ELF section " + name + " is missing.");
            return found!;
        }

        private void ReadRelativeRelocations()
        {
            uint kind = Machine == 62 ? 8u : 1027u;
            foreach (Section section in sections)
            {
                if (section.Kind != 4 || (section.Flags & 2) == 0) continue;
                Require(section.EntrySize >= 24 && section.Size % section.EntrySize == 0,
                    "ELF allocatable RELA table has an unsupported entry width.");
                int count = Index(section.Size / section.EntrySize);
                for (int i = 0; i < count; ++i)
                {
                    int at = Data(checked(section.Offset + (ulong)i * section.EntrySize), 24);
                    ulong info = U64(at + 8);
                    if ((uint)info != kind || (info >> 32) != 0) continue;
                    ulong address = U64(at);
                    Require(!relative.ContainsKey(address), "ELF contains duplicate relative relocations.");
                    relative.Add(address, U64(at + 16));
                }
            }
        }

        // BFD leaves link-time values in relocated slots; LLD can leave zero and only a RELA addend.
        private ulong Pointer(ulong address)
        {
            ulong value;
            if (relative.TryGetValue(address, out value)) return value;
            return U64(Virtual(address, 8));
        }

        public Range HydrationData()
        {
            Section modules = Find("__modules");
            Require(modules.Size % 8 == 0, "ELF module pointer table is not word-sized.");
            ulong header = 0;
            for (ulong i = 0; i < modules.Size; i += 8)
            {
                ulong entry = Pointer(checked(modules.Address + i));
                if (entry == 0) continue;
                Require(header == 0, "Startup packing requires one Native AOT logical module.");
                header = entry;
            }
            Require(header != 0, "ELF module pointer table is empty.");
            int at = Virtual(header, 16);
            Require(U32(at) == 0x00525452, "Native AOT ReadyToRun header signature is invalid.");
            int count = U16(at + 12);
            int stride = Bytes[at + 14];
            Require(stride == 16 && Bytes[at + 15] == 1, "Expected the .NET 11 ReadyToRun ELF64 sized section row.");
            Virtual(header, checked(16 + count * stride));
            Range? found = null;
            for (int i = 0; i < count; ++i)
            {
                ulong address = checked(header + 16 + (ulong)(i * stride));
                int row = Virtual(address, stride);
                if (U32(row) != 207) continue;
                Require(found == null, "ReadyToRun hydration row is duplicated.");
                int length = Index(U32(row + 4));
                Require(length >= HydrationHeaderBytes, "ReadyToRun hydration symbol has no .NET 11 stream header.");
                ulong begin = Pointer(address + 8);
                found = new Range(begin, Virtual(begin, length), length);
            }
            Require(found != null, "Native AOT hydration section is missing.");
            return found!;
        }

        public int Virtual(ulong address, int length)
        {
            foreach (Section section in sections)
            {
                if (section.Kind == 8 || (section.Flags & 2) == 0 || address < section.Address) continue;
                ulong delta = address - section.Address;
                if (delta <= section.Size && (ulong)length <= section.Size - delta)
                    return Data(checked(section.Offset + delta), length);
            }
            throw new InvalidDataException("ELF virtual range has no file-backed allocation: 0x" + address.ToString("x", CultureInfo.InvariantCulture) + ".");
        }

        private string Text(ulong offset, int size, uint index)
        {
            Require(index < size, "ELF section-name offset is invalid.");
            int begin = checked((int)offset + (int)index);
            int end = begin;
            int stop = checked((int)offset + size);
            while (end < stop && Bytes[end] != 0) ++end;
            Require(end < stop, "ELF section name has no terminator.");
            return Encoding.UTF8.GetString(Bytes, begin, end - begin);
        }

        public ulong AddSigned(ulong address, int delta)
        {
            if (delta >= 0) return checked(address + (uint)delta);
            return checked(address - (ulong)-(long)delta);
        }

        public int Data(ulong offset, int length)
        {
            Require(offset <= (ulong)Bytes.Length && length >= 0 && (ulong)length <= (ulong)Bytes.Length - offset,
                "ELF byte range extends beyond the file.");
            return Index(offset);
        }

        public ushort U16(int offset) { Data((ulong)offset, 2); return (ushort)(Bytes[offset] | Bytes[offset + 1] << 8); }
        public uint U32(int offset) { Data((ulong)offset, 4); return (uint)(Bytes[offset] | Bytes[offset + 1] << 8 | Bytes[offset + 2] << 16 | Bytes[offset + 3] << 24); }
        public int I32(int offset) { return unchecked((int)U32(offset)); }
        public ulong U64(int offset) { return U32(offset) | (ulong)U32(checked(offset + 4)) << 32; }
    }

    private sealed class Section
    {
        public readonly string Name;
        public readonly uint Kind;
        public readonly ulong Flags, Address, Offset, Size, EntrySize;
        public Section(string name, uint kind, ulong flags, ulong address, ulong offset, ulong size, ulong entrySize)
        { Name = name; Kind = kind; Flags = flags; Address = address; Offset = offset; Size = size; EntrySize = entrySize; }
    }

    private sealed class Range
    {
        public readonly ulong Address;
        public readonly int Offset, Length;
        public Range(ulong address, int offset, int length) { Address = address; Offset = offset; Length = length; }
    }

    private static int BitmapWords(int bytes) { return checked((int)(((long)bytes + 511) / 512)); }
    private static int Align(int value, int alignment) { return checked((value + alignment - 1) / alignment * alignment); }
    private static int Index(ulong value) { Require(value <= int.MaxValue, "ELF payload exceeds the build-task array size."); return (int)value; }
    private static void Require(bool test, string reason) { if (!test) throw new InvalidDataException(reason); }
    private static void Store32(byte[] data, int at, uint n) { for (int i = 0; i < 4; ++i) data[at + i] = (byte)(n >> (8 * i)); }
    private static void Store64(byte[] data, int at, ulong n) { for (int i = 0; i < 8; ++i) data[at + i] = (byte)(n >> (8 * i)); }
    private static bool Zero(byte[] data, int start, int count) { for (int i = 0; i < count; ++i) if (data[start + i] != 0) return false; return true; }
    private static bool Matches(byte[] image, int start, byte[] data) { for (int i = 0; i < data.Length; ++i) if (image[start + i] != data[i]) return false; return true; }

    private static void PatchExecutable(string path, byte[] bytes, int start, int count)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // Copy preserves the executable's mode. Rewrite only the fixed
            // reservation before making the packed copy visible.
            File.Copy(path, temporary);
            using (var file = new FileStream(temporary, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                file.Position = start;
                file.Write(bytes, start, count);
            }
            File.Replace(temporary, path, null);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static void WriteChanged(string path, byte[] content)
    {
        if (File.Exists(path))
        {
            byte[] existing = File.ReadAllBytes(path);
            if (existing.Length == content.Length && Matches(existing, 0, content)) return;
        }
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, content);
            if (File.Exists(full)) File.Replace(temporary, full, null);
            else File.Move(temporary, full);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
