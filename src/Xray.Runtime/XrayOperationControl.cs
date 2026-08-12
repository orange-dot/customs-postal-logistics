using System.Collections.Immutable;
using CustomsPostalLogistics.Shared.Contracts;
using CustomsPostalLogistics.Xray.Contracts;

namespace CustomsPostalLogistics.Xray.Runtime;

public sealed record XrayOperationRecord(
    XrayOperationId OperationId,
    TransitId TransitId,
    string PayloadHash,
    XrayOperationKind OperationKind,
    long DeviceEpoch,
    long LineOwnerEpoch,
    XrayOperationStatus Status);

public sealed record XrayProcessState(
    ImmutableDictionary<XrayOperationId, XrayOperationRecord> Operations,
    long? DeviceEpoch,
    bool ReconciliationRequired)
{
    public static XrayProcessState Empty { get; } = new(
        ImmutableDictionary<XrayOperationId, XrayOperationRecord>.Empty,
        null,
        false);
}

public union XrayRecoveryDecision(
    XrayStatusApplied,
    XrayIdenticalRetryAllowed,
    XrayReconciliationRequired);

public sealed record XrayStatusApplied(XrayProcessState State);

public sealed record XrayIdenticalRetryAllowed(XrayProcessState State, XrayOperationRecord Operation);

public sealed record XrayReconciliationRequired(XrayProcessState State, string Reason);

public static class XrayOperationControl
{
    public static XrayRecoveryDecision ApplyStatus(
        XrayProcessState state,
        XrayOperationRecord expected,
        XrayOperationResult result)
    {
        if (result.OperationId != expected.OperationId)
        {
            return Reconcile(state, "operation-id-mismatch");
        }
        if (state.DeviceEpoch is { } knownEpoch && result.DeviceEpoch != knownEpoch)
        {
            return Reconcile(state, "device-epoch-changed");
        }
        if (expected.DeviceEpoch != 0 && result.DeviceEpoch != expected.DeviceEpoch)
        {
            return Reconcile(state, "operation-device-epoch-mismatch");
        }
        if (result.LineOwnerEpoch != 0 && result.LineOwnerEpoch != expected.LineOwnerEpoch)
        {
            return Reconcile(state, "operation-owner-epoch-mismatch");
        }
        if (result.OperationKind is { } operationKind && operationKind != expected.OperationKind)
        {
            return Reconcile(state, "operation-kind-conflict");
        }
        if (result.PayloadHash is { } hash && hash != expected.PayloadHash)
        {
            return Reconcile(state, "operation-payload-conflict");
        }

        return result.Status switch
        {
            XrayOperationStatus.Accepted or
            XrayOperationStatus.Completed or
            XrayOperationStatus.ReturnReady => Applied(state, expected with
            {
                DeviceEpoch = result.DeviceEpoch,
                Status = result.Status,
            }),
            XrayOperationStatus.NotSeen => new XrayIdenticalRetryAllowed(
                state with { DeviceEpoch = result.DeviceEpoch }, expected with { DeviceEpoch = result.DeviceEpoch }),
            XrayOperationStatus.OperationConflict => Reconcile(state, "operation-conflict"),
            XrayOperationStatus.OperationUnknownAfterRestart => Reconcile(state, "operation-unknown-after-restart"),
            XrayOperationStatus.DeviceBusy => Reconcile(state, "device-busy"),
            XrayOperationStatus.DeviceFault => Reconcile(state, $"device-fault:{result.Code}"),
            XrayOperationStatus.StaleOwnerEpoch => Reconcile(state, "stale-owner-epoch"),
            _ => throw new ArgumentOutOfRangeException(nameof(result)),
        };
    }

    private static XrayStatusApplied Applied(XrayProcessState state, XrayOperationRecord operation) => new(
        state with
        {
            DeviceEpoch = operation.DeviceEpoch,
            Operations = state.Operations.SetItem(operation.OperationId, operation),
        });

    private static XrayReconciliationRequired Reconcile(XrayProcessState state, string reason) => new(
        state with { ReconciliationRequired = true },
        reason);
}
