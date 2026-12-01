using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        internal int RemoteQualificationSites { get; private set; }

        private bool ReadyQualification(int pc, HpirImport import, IReadOnlyList<int> arguments)
        {
            var (operation, _, text) = HpirPathImports.Decode(import.Binding);
            if (operation != HpirPathOp.Qualify) return false;
            Load(arguments[1], 8);
            Emit(0x48, 0x89, 0xc2, 0x83, 0xe0, HpirConnectionAbi.Mask);
            Emit(0x3c, (byte)ConnectionKind.Ssh);
            boundaries.Add((Conditional(0x82), pc));
            Emit(0x3c, (byte)ConnectionKind.Wsl);
            boundaries.Add((Conditional(0x87), pc));
            Emit(0x41, 0x89, 0xc0, 0x48, 0x83, 0xe2, unchecked((byte)~HpirConnectionAbi.Mask));
            Load(arguments[2], 8);
            if (!text) Memory(0x8b, A, A, HpirPathImports.Raw, wide: true);
            Emit(0x49, 0x89, 0xc1); // capture input before writing a possibly aliased output
            Load(arguments[0], 8);
            Memory(0xc7, 0, A, HpirPathImports.Endpoint, wide: true); Dword(0);
            Memory(0x88, 8, A, HpirPathImports.Endpoint);
            Memory(0xc6, 0, A, HpirPathImports.IsQualified); Emit(1);
            Memory(0x89, 9, A, HpirPathImports.Raw, wide: true);
            Memory(0xc7, 0, A, HpirPathImports.Directory, wide: true); Dword(0);
            Memory(0xc7, 0, A, HpirPathImports.Home, wide: true); Dword(0);
            Memory(0xc7, 0, A, HpirPathImports.Spelling, wide: true); Dword(0);
            Memory(0x89, 2, A, HpirPathImports.EndpointAddress, wide: true);
            ++RemoteQualificationSites;
            return true;
        }
    }
}
