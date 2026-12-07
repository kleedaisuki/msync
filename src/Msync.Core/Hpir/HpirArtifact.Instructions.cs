using System.Buffers.Binary;

namespace Msync.Core.Hpir;

public static partial class HpirArtifact
{
    private const int InstructionBytes = 1 + 3 * sizeof(int) + sizeof(long);
    private const int InstructionsPerBlock = 4096 / InstructionBytes;

    private static void WriteInstructions(BinaryWriter writer, ReadOnlySpan<HpirInstruction> instructions)
    {
        writer.Write(instructions.Length);
        Span<byte> buffer = stackalloc byte[Math.Min(instructions.Length, InstructionsPerBlock) * InstructionBytes];
        while (!instructions.IsEmpty)
        {
            int count = Math.Min(instructions.Length, InstructionsPerBlock);
            for (int i = 0; i < count; ++i)
            {
                ref readonly var instruction = ref instructions[i];
                var row = buffer.Slice(i * InstructionBytes, InstructionBytes);
                row[0] = (byte)instruction.Op;
                BinaryPrimitives.WriteInt32LittleEndian(row[1..], instruction.D);
                BinaryPrimitives.WriteInt32LittleEndian(row[5..], instruction.A);
                BinaryPrimitives.WriteInt32LittleEndian(row[9..], instruction.B);
                BinaryPrimitives.WriteInt64LittleEndian(row[13..], instruction.Immediate);
            }
            writer.Write(buffer[..(count * InstructionBytes)]);
            instructions = instructions[count..];
        }
    }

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
