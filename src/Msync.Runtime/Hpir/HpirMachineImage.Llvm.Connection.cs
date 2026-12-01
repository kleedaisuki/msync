using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class LlvmEmitter
    {
        internal int RemoteQualificationSites { get; private set; }

        private bool ReadyQualification(int pc, HpirImport import, IReadOnlyList<int> arguments)
        {
            var (operation, _, text) = HpirPathImports.Decode(import.Binding);
            if (operation != HpirPathOp.Qualify) return false;
            string connection = Read(arguments[1], "i64");
            string kind = Value($"and i64 {connection}, {HpirConnectionAbi.Mask}");
            string remote = Value($"or i1 {Value($"icmp eq i64 {kind}, {(int)ConnectionKind.Ssh}")}, {Value($"icmp eq i64 {kind}, {(int)ConnectionKind.Wsl}")}");
            Bail(Value($"xor i1 {remote}, true"), pc);
            string raw = Read(arguments[2], "ptr");
            if (!text) raw = Load(Address(raw, HpirPathImports.Raw), "ptr");
            string endpoint = Value($"inttoptr i64 {Value($"and i64 {connection}, {~(long)HpirConnectionAbi.Mask}")} to ptr");
            string output = Read(arguments[0], "ptr");
            // Both borrowed inputs precede publication into a potentially aliased record.
            Store(Address(output, HpirPathImports.Endpoint), "i64", "0");
            Store(Address(output, HpirPathImports.Endpoint), "i8", Value($"trunc i64 {kind} to i8"));
            Store(Address(output, HpirPathImports.IsQualified), "i8", "1");
            Store(Address(output, HpirPathImports.Raw), "ptr", raw);
            Store(Address(output, HpirPathImports.Directory), "ptr", "null");
            Store(Address(output, HpirPathImports.Home), "ptr", "null");
            Store(Address(output, HpirPathImports.Spelling), "ptr", "null");
            Store(Address(output, HpirPathImports.EndpointAddress), "ptr", endpoint);
            RemoteQualificationSites++;
            return true;
        }
    }
}
