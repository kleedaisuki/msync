using Msync.Core.Llvm;

internal static class CoreAttributeProperties
{
    internal static int Run()
    {
        LlvmContext context = new();
        var i32 = LlvmType.GetInt32Ty(context);
        var ptr = LlvmPointerType.Get(context, 0);
        var function = LlvmFunction.Create(LlvmFunctionType.Get(i32, [ptr]), LlvmLinkage.ExternalLinkage);
        var caller = LlvmFunction.Create(LlvmFunctionType.Get(i32, [ptr]), LlvmLinkage.InternalLinkage);
        var call = new LlvmCallInstruction(function.FunctionType, function, [caller.Arguments[0]]);
        function.SetParamAttributes(0, new() { CaptureInfo = LlvmCaptureInfo.RetOnly(LlvmCaptureComponents.ReadProvenance),
            Flags = LlvmAttributeKind.ReadOnly | LlvmAttributeKind.NoUndef });
        Program.Require(call.GetParamAttributes(0).IsEmpty && call.ParamHasAttr(0, LlvmAttributeKind.ReadOnly)
            && call.IsPassingUndefUB(0), "Callsite payloads and effective function queries must remain distinct.");
        Program.Require(!call.GetCaptureInfo(0).CapturesFullProvenance && call.GetCaptureInfo(0).IsRetOnly,
            "Read-provenance return capture is not full-provenance capture.");
        call.SetParamAttributes(0, new() { CaptureInfo = LlvmCaptureInfo.None(), Alignment = new(16) });
        Program.Require(call.DoesNotCapture(0) && call.GetParamAlign(0) == new LlvmAlign(16),
            "Call captures intersect declaration and callsite; call alignment is own payload.");
        var clone = (LlvmCallInstruction)call.Clone();
        clone.SetParamAttributes(0, new() { Alignment = new(4) });
        Program.Require(call.GetParamAlign(0) == new LlvmAlign(16), "Clone attribute dictionary must not alias original.");
        function.ReturnAttributes = new() { Range = new(new(32, 1), new(32, 10)) };
        call.ReturnAttributes = new() { Range = new(new(32, 4), new(32, 12)),
            Flags = LlvmAttributeKind.NoUndef };
        Program.Require(call.GetRange() == new LlvmConstantRange(new LlvmAPInt(32, 4), new LlvmAPInt(32, 10)),
            "Effective return range must intersect source modular intervals.");
        call.DropPoisonGeneratingAnnotations();
        Program.Require(call.ReturnAttributes.Range is null &&
            call.ReturnAttributes.NoUndef && call.GetParamAlign(0) is null,
            "Dropping poison annotations must not drop UB-implying noundef.");
        call.DropUBImplyingAttrsAndMetadata();
        Program.Require(!call.ReturnAttributes.NoUndef,
            "UB-implying annotation drop edits only callsite attributes.");
        Program.Require(function.ReturnAttributes.Range is not null && call.IsPassingUndefUB(0),
            "Declaration attributes survive callsite annotation dropping.");

        var pointerFunction = LlvmFunction.Create(LlvmFunctionType.Get(ptr, []), LlvmLinkage.ExternalLinkage);
        pointerFunction.ReturnAttributes = new() { DereferenceableBytes = 8 };
        var pointerCall = new LlvmCallInstruction(pointerFunction.FunctionType, pointerFunction, [])
        { ReturnAttributes = new() { DereferenceableBytes = 4, Flags = LlvmAttributeKind.NoUndef | LlvmAttributeKind.NonNull } };
        Program.Require(pointerCall.GetRetDereferenceableBytes() == 8, "Effective return dereferenceability takes the source maximum.");
        pointerCall.DropPoisonGeneratingAnnotations();
        Program.Require(!pointerCall.ReturnAttributes.NonNull && pointerCall.ReturnAttributes.NoUndef,
            "Poison annotation removal drops nonnull but retains noundef on a pointer return.");
        pointerCall.DropUBImplyingAttrsAndMetadata();
        Program.Require(pointerCall.ReturnAttributes.DereferenceableBytes is null && !pointerCall.ReturnAttributes.NoUndef,
            "UB annotation removal drops actual pointer dereferenceability and noundef payloads.");

        var a = new LlvmParameterAttributes { Range = new(new(32, 1), new(32, 5)) };
        var b = new LlvmParameterAttributes { Range = new(new(32, 3), new(32, 8)) };
        Program.Require(a.TryIntersect(b, out var common) && common.Range?.ToConstantRange() == new LlvmConstantRange(new LlvmAPInt(32, 1), new LlvmAPInt(32, 8)),
            "Integer range attribute intersection uses modular range union.");
        a = new() { Alignment = new(16), CaptureInfo = LlvmCaptureInfo.None() };
        b = new() { Alignment = new(4), CaptureInfo = LlvmCaptureInfo.RetOnly() };
        Program.Require(a.TryIntersect(b, out common) && common.Alignment == new LlvmAlign(4) && common.CaptureInfo == LlvmCaptureInfo.RetOnly(),
            "Pointer attribute intersection takes minimum alignment and capture union.");
        a = a with { ByValType = i32 }; b = b with { ByValType = i32 };
        Program.Require(!a.TryIntersect(b, out _), "Byval makes alignment an ABI-preserved attribute.");
        a = new() { NoFPClass = LlvmFPClassTest.NaN }; b = new() { NoFPClass = LlvmFPClassTest.QNaN };
        Program.Require(a.TryIntersect(b, out common) && common.NoFPClass == LlvmFPClassTest.QNaN,
            "Floating-point class attributes intersect their exclusion masks.");

        var x = LlvmConstantInt.Get(i32, 2);
        var add = new LlvmBinaryOperator(LlvmOpcode.Add, x, x) { HasNoSignedWrap = true, HasNoUnsignedWrap = true };
        var copied = new LlvmBinaryOperator(LlvmOpcode.Add, x, x);
        copied.CopyIRFlags(add);
        Program.Require(copied.HasNoSignedWrap && copied.HasNoUnsignedWrap, "IR flag copy must retain both wrap flags.");
        copied.DropPoisonGeneratingFlags();
        Program.Require(!copied.HasPoisonGeneratingFlags(), "Poison flag removal must clear overflowing binary flags.");
        var signed = new LlvmCmpPredicateInfo(LlvmCmpPredicate.ICmpSlt, true);
        var unsigned = new LlvmCmpPredicateInfo(LlvmCmpPredicate.ICmpUlt);
        Program.Require(LlvmCmpPredicateInfo.GetMatching(signed, unsigned)?.Predicate == LlvmCmpPredicate.ICmpUlt &&
            LlvmCmpPredicateInfo.GetMatching(new(LlvmCmpPredicate.ICmpSlt), unsigned) is null,
            "Only an explicit same-sign flag permits matching flipped signedness.");
        function.DenormalFPEnvironment = new(LlvmDenormalModeInfo.IEEE, LlvmDenormalModeInfo.PreserveSign);
        Program.Require(function.GetDenormalMode((LlvmAPFloatSemantics)2).InputsAreZero &&
            function.GetDenormalMode((LlvmAPFloatSemantics)3) == LlvmDenormalModeInfo.IEEE,
            "F32 denormal environment must override only single precision.");
        function.VScaleRange = new(4, 4);
        Program.Require(function.GetVScaleValue() == 4, "A fixed vscale source range must return its positive singleton.");
        var module = new LlvmModule("droppable", context);
        var condition = new LlvmICmpInstruction(LlvmCmpPredicate.ICmpEq, x, x);
        var assume = LlvmIntrinsic.CreateAssumption(condition, module, [new("nonnull", [caller.Arguments[0]])]);
        Program.Require(condition.HasNUndroppableUses(0), "Assume condition is a droppable use, not an ordinary use.");
        condition.DropDroppableUses();
        Program.Require(assume.GetArgument(0) is LlvmConstantInt { IsOne: true } && condition.UseEmpty,
            "Dropped assumption condition must become literal true.");
        LlvmValue.DropDroppableUse(assume.GetOperandUse(1));
        Program.Require(assume.GetOperandBundleAt(0).Tag == "ignore" && assume.GetOperand(1) is LlvmPoisonValue,
            "Dropped bundle operand must become poison and retag the actual owning bundle.");
        condition.DeleteValue();
        return 23 + LookupProperties(context);
    }

    private static int LookupProperties(LlvmContext context)
    {
        int checks = 0;
        var pointer = LlvmPointerType.Get(context);
        var i32 = LlvmType.GetInt32Ty(context);
        var type = LlvmFunctionType.Get(pointer, [pointer, pointer, pointer]);
        var function = LlvmFunction.Create(type, LlvmLinkage.ExternalLinkage);
        var other = LlvmFunction.Create(type, LlvmLinkage.ExternalLinkage);
        var caller = LlvmFunction.Create(type, LlvmLinkage.InternalLinkage);
        var call = new LlvmCallInstruction(type, function, caller.Arguments);
        Check(call.GetReturnedArgOperand() is null && !call.ParamHasAttr(1, LlvmAttributeKind.NonNull),
            "Absent maps have neither returned nor ordinary parameter attributes.");
        function.AddParamAttr(0, LlvmAttributeKind.Returned);
        call.AddParamAttr(2, LlvmAttributeKind.Returned);
        call.AddParamAttr(1, LlvmAttributeKind.Returned);
        Check(ReferenceEquals(call.GetReturnedArgOperand(), caller.Arguments[1]),
            "The lowest own returned index takes precedence over a lower callee index.");
        call.RemoveParamAttr(1, LlvmAttributeKind.Returned);
        Check(ReferenceEquals(call.GetReturnedArgOperand(), caller.Arguments[2]),
            "Removing an own returned attribute immediately exposes the next own index.");
        call.SetParamAttributes(2, default);
        Check(ReferenceEquals(call.GetReturnedArgOperand(), caller.Arguments[0]),
            "Removing the last own returned attribute exposes callee attributes.");
        function.RemoveParamAttr(0, LlvmAttributeKind.Returned);
        Check(call.GetReturnedArgOperand() is null,
            "An allocated but emptied attribute map cannot retain a returned result.");
        function.AddParamAttr(2, LlvmAttributeKind.Returned);
        function.AddParamAttr(1, LlvmAttributeKind.Returned);
        Check(ReferenceEquals(call.GetReturnedArgOperand(), caller.Arguments[1]),
            "Declared returned attributes retain ascending index order, not insertion order.");
        other.AddParamAttr(0, LlvmAttributeKind.Returned);
        call.CalledOperand = other;
        Check(ReferenceEquals(call.GetReturnedArgOperand(), caller.Arguments[0]),
            "Changing the callee immediately changes the effective returned argument.");
        call.CalledOperand = function;
        function.SetParamAttributes(1, default);
        function.SetParamAttributes(2, default);
        function.AddParamAttr(7, LlvmAttributeKind.Returned);
        Check(call.GetReturnedArgOperand() is null,
            "Declared returned attributes beyond the call argument count remain invisible.");
        function.SetParamAttributes(7, default);
        call.SetParamAttributes(1, new() { Alignment = new(16), Flags = LlvmAttributeKind.NonNull });
        var valueSnapshot = call.GetParamAttributes(1);
        var cloned = (LlvmCallInstruction)call.Clone();
        cloned.AddParamAttr(0, LlvmAttributeKind.Returned);
        cloned.SetParamAttributes(1, new() { Alignment = new(4) });
        Check(call.GetReturnedArgOperand() is null && call.ParamHasAttr(1, LlvmAttributeKind.NonNull) &&
            !cloned.ParamHasAttr(1, LlvmAttributeKind.NonNull),
            "Ref-based lookups preserve clone dictionary ownership.");
        call.SetParamAttributes(1, default);
        Check(valueSnapshot.Alignment == new LlvmAlign(16) && valueSnapshot.NonNull &&
            call.GetParamAttributes(1).IsEmpty,
            "The public attribute getter returns a value snapshot, not an alias into the table.");
        call.CopyAttributesFrom(cloned);
        cloned.RemoveParamAttr(0, LlvmAttributeKind.Returned);
        Check(ReferenceEquals(call.GetReturnedArgOperand(), caller.Arguments[0]) && cloned.GetReturnedArgOperand() is null,
            "Attribute replacement and later clone edits do not invalidate copied ownership.");

        LlvmParameterAttributes[] payloads = [
            new() { Alignment = new(8) }, new() { DereferenceableBytes = 0 },
            new() { DereferenceableOrNullBytes = 0 }, new() { CaptureInfo = LlvmCaptureInfo.None() },
            new() { Range = new(new(32, 1), new(32, 4)) }, new() { NoFPClass = LlvmFPClassTest.NaN },
            new() { ByValType = i32 }, new() { ByRefType = i32 }, new() { StructRetType = i32 },
            new() { PreallocatedType = i32 }, new() { InAllocaType = i32 }, new() { ElementType = i32 },
            new() { DeadOnReturnBytes = 0 }, new() { Initializes = [] },
            new() { Flags = LlvmAttributeKind.NonNull | LlvmAttributeKind.Returned }
        ];
        foreach (var payload in payloads)
        {
            call.SetParamAttributes(0, default);
            function.SetParamAttributes(0, payload);
            foreach (var attribute in Enum.GetValues<LlvmAttributeKind>())
                Check(call.ParamHasAttr(0, attribute) == payload.Has(attribute) &&
                    function.ParamHasAttr(0, attribute) == payload.Has(attribute),
                    "Readonly reference lookup retains every payload-based presence rule.");
            function.SetParamAttributes(0, default);
            call.SetParamAttributes(0, payload);
            foreach (var attribute in Enum.GetValues<LlvmAttributeKind>())
                Check(call.ParamHasAttr(0, attribute) == payload.Has(attribute),
                    "Own payload lookup retains the complete public Has semantics.");
        }

        function.SetParamAttributes(0, new() { Flags = LlvmAttributeKind.ReadNone |
            LlvmAttributeKind.ReadOnly | LlvmAttributeKind.WriteOnly });
        var reading = new LlvmCallInstruction(type, function, caller.Arguments,
            [new("deopt", [caller.Arguments[0]])]);
        Check(reading.ParamHasAttr(0, LlvmAttributeKind.ReadOnly) &&
            !reading.ParamHasAttr(0, LlvmAttributeKind.ReadNone) && !reading.ParamHasAttr(0, LlvmAttributeKind.WriteOnly),
            "Reading bundles mask only the corresponding inherited memory attributes.");
        var clobbering = new LlvmCallInstruction(type, function, caller.Arguments,
            [new("unknown", [caller.Arguments[0]])]);
        Check(!clobbering.ParamHasAttr(0, LlvmAttributeKind.ReadOnly) &&
            !clobbering.ParamHasAttr(0, LlvmAttributeKind.ReadNone) &&
            !clobbering.ParamHasAttr(0, LlvmAttributeKind.WriteOnly),
            "Unknown bundles continue to mask inherited read and write restrictions.");
        clobbering.AddParamAttr(0, LlvmAttributeKind.ReadOnly);
        Check(clobbering.ParamHasAttr(0, LlvmAttributeKind.ReadOnly),
            "Own attributes retain precedence over inherited bundle restrictions.");
        var module = new LlvmModule("attribute-assume", context);
        var assume = LlvmIntrinsic.CreateAssumption(LlvmConstantInt.GetTrue(context), module,
            [new("unknown", [caller.Arguments[0]])]);
        Check(assume.GetParamAttributes(0).IsEmpty && assume.CalledFunction!.GetParamAttributes(0).IsEmpty &&
            assume.ParamHasAttr(0, LlvmAttributeKind.NoUndef) &&
            assume.CalledFunction.ParamHasAttr(0, LlvmAttributeKind.NoUndef) &&
            !assume.CalledFunction.ParamHasAttr(1, LlvmAttributeKind.NoUndef),
            "Assume retains implicit noundef on exactly its condition without an explicit table entry.");
        return checks;

        void Check(bool condition, string message)
        {
            Program.Require(condition, message);
            ++checks;
        }
    }
}
