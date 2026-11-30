using System.Buffers.Binary;

namespace Msync.Core.Hpir;

public static partial class HpirArtifact
{
    private const int InstructionBytes = 1 + 3 * sizeof(int) + sizeof(long);
    private const int InstructionsPerBlock = 4096 / InstructionBytes;

    private static HpirInstruction[] ReadInstructions(ImageReader reader)
    {
        int count = reader.ReadTableCount(InstructionBytes);
        if (count == 0) return [];
        if (!reader.Bounded)
        {
            reader.ObserveStreamingInstructionTable();
            return ReadStreamingArray(reader, static input => new HpirInstruction((HpirOp)input.ReadByte(),
                input.ReadInt32(), input.ReadInt32(), input.ReadInt32(), input.ReadInt64()), count);
        }

        var instructions = new HpirInstruction[count];
        Span<byte> buffer = stackalloc byte[Math.Min(count, InstructionsPerBlock) * InstructionBytes];
        for (int start = 0; start < count;)
        {
            int size = Math.Min(count - start, InstructionsPerBlock);
            Span<byte> block = buffer[..(size * InstructionBytes)];
            reader.BaseStream.ReadExactly(block);
            DecodeInstructions(block, instructions.AsSpan(start, size));
            reader.ObserveInstructionBlock(size);
            start += size;
        }
        return instructions;
    }

    private static void DecodeInstructions(ReadOnlySpan<byte> block, Span<HpirInstruction> instructions)
    {
        for (int i = 0; i < instructions.Length; ++i)
        {
            var row = block.Slice(i * InstructionBytes, InstructionBytes);
            instructions[i] = new((HpirOp)row[0], BinaryPrimitives.ReadInt32LittleEndian(row[1..]),
                BinaryPrimitives.ReadInt32LittleEndian(row[5..]), BinaryPrimitives.ReadInt32LittleEndian(row[9..]),
                BinaryPrimitives.ReadInt64LittleEndian(row[13..]));
        }
    }
}
