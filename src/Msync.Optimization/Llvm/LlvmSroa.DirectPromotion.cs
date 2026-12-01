// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
using Msync.Core.Llvm;

namespace Msync.Optimization.Llvm;

public static partial class LlvmSroa
{
    internal sealed partial class State
    {
        private bool TryDirectPromotion(LlvmAllocaInstruction alloca)
        {
            Count("sroa.direct_promotion.queries");
            if (alloca.InAlloca || alloca.SwiftError || !alloca.AllocatedType.IsSingleValueType())
            {
                Count("sroa.direct_promotion.unsupported_type_or_role");
                return false;
            }
            List<LlvmAllocaInstruction>? dependencies = null;
            foreach (var use in alloca.UseEdges)
            {
                Count("sroa.direct_promotion.uses");
                switch (use.User)
                {
                    case LlvmLoadInstruction load when load.IsSimple && !load.IsElementwise &&
                        !load.HasInvariantLoadMetadata && ReferenceEquals(load.Type, alloca.AllocatedType):
                        Count("sroa.direct_promotion.loads");
                        break;
                    case LlvmStoreInstruction store when store.IsSimple && !store.IsElementwise &&
                        ReferenceEquals(store.PointerOperand, alloca) &&
                        !ReferenceEquals(store.ValueOperand, alloca) &&
                        ReferenceEquals(store.ValueOperand.Type, alloca.AllocatedType):
                        Count("sroa.direct_promotion.stores");
                        if (store.ValueOperand.Type.IsPointerTy() &&
                            LlvmValueTracking.StripInBoundsOffsets(store.ValueOperand) is LlvmAllocaInstruction dependency)
                            (dependencies ??= []).Add(dependency);
                        break;
                    default:
                        Count("sroa.direct_promotion.requires_slice_analysis");
                        return false;
                }
            }
            // SliceBuilder visits the use worklist in reverse order. Preserve the resulting
            // post-promotion order, including address dependencies discovered by RewriteStore.
            if (dependencies is not null)
                for (int i = dependencies.Count - 1; i >= 0; --i)
                {
                    PostPromotionWorklist.Add(dependencies[i]);
                    Count("sroa.direct_promotion.address_dependencies");
                }
            PromotableAllocas.Add(alloca);
            Count("sroa.direct_promotion.accepted");
            return true;
        }
    }
}
