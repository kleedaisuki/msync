// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
// LLVM a55e64432a516fd6507d3ecfba7407cfe425f940: IR/Attributes.h AttributeList queries.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Msync.Core.Llvm;

public readonly partial record struct LlvmParameterAttributes
{
    internal static bool Has(Dictionary<int, LlvmParameterAttributes>? table, int index,
        LlvmAttributeKind attribute, CompilationTrace? trace)
    {
        trace?.AddMetric("llvm.attributes.parameter.queries");
        if (table is null)
        { trace?.AddMetric("llvm.attributes.parameter.empty_map"); return false; }
        ref readonly var attributes = ref CollectionsMarshal.GetValueRefOrNullRef(table, index);
        if (Unsafe.IsNullRef(in attributes))
        { trace?.AddMetric("llvm.attributes.parameter.missing"); return false; }
        trace?.AddMetric("llvm.attributes.parameter.present");
        return attributes.Has(attribute);
    }

    internal static int FirstReturned(Dictionary<int, LlvmParameterAttributes>? table, int count,
        CompilationTrace? trace)
    {
        trace?.AddMetric("llvm.attributes.returned.queries");
        if (table is null)
        { trace?.AddMetric("llvm.attributes.returned.empty_map"); return -1; }
        for (int index = 0; index < count; ++index)
        {
            trace?.AddMetric("llvm.attributes.returned.slots");
            ref readonly var attributes = ref CollectionsMarshal.GetValueRefOrNullRef(table, index);
            if (!Unsafe.IsNullRef(in attributes) && attributes.Returned) return index;
        }
        return -1;
    }
}
