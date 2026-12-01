using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        private bool? pathAuthority;
        internal int PathCaptureSites { get; private set; }
        internal int PathAuthoritySites { get; private set; }

        private bool ReadyPathCapture(HpirImport import, IReadOnlyList<int> arguments)
        {
            var (operation, _, _) = HpirPathImports.Decode(import.Binding);
            if (operation is not (HpirPathOp.FromText or HpirPathOp.FromLiteral)) return false;
            pathAuthority ??= program.Imports.Any(static item => item.Service == HpirService.Path
                && HpirPathImports.Decode(item.Binding).Op == HpirPathOp.SetWorkingDirectory);
            // Literal-bank anchors are immutable; live directory authority remains with its owner.
            if (operation == HpirPathOp.FromText && pathAuthority.Value)
            {
                ++PathAuthoritySites;
                return false;
            }
            // Capture borrowed operands before publishing an aliased result.
            Load(arguments[1], 8);
            Emit(0x49, 0x89, 0xc0);
            Memory(0x8b, 2, Context, State.LiteralOffset, wide: true);
            int anchor = checked(HpirLiteralBank.DirectoryIndex(program) * sizeof(ulong));
            Memory(0x8b, 9, 2, anchor, wide: true);
            Memory(0x8b, 10, 2, checked(anchor + sizeof(ulong)), wide: true);
            Load(arguments[0], 8);
            Memory(0xc7, 0, A, HpirPathImports.Endpoint, wide: true); Dword(0);
            Memory(0x89, 8, A, HpirPathImports.Raw, wide: true);
            Memory(0x89, 9, A, HpirPathImports.Directory, wide: true);
            Memory(0x89, 10, A, HpirPathImports.Home, wide: true);
            Memory(0xc7, 0, A, HpirPathImports.Spelling, wide: true); Dword(0);
            Memory(0xc7, 0, A, HpirPathImports.EndpointAddress, wide: true); Dword(0);
            ++PathCaptureSites;
            return true;
        }
    }
}
