namespace LineHandlingChecks;

using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.LineHandling.Runtime;

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static T Is<T>(object value, string message)
    {
        if (value is T expected)
        {
            return expected;
        }

        throw new InvalidOperationException($"{message}; actual={value.GetType().Name}");
    }

    public static ReadyLine Ready(LineState state, string message) => state switch
    {
        ReadyLine ready => ready,
        UninitializedLine => throw new InvalidOperationException($"{message}; actual=UninitializedLine"),
        ExecutingMovement => throw new InvalidOperationException($"{message}; actual=ExecutingMovement"),
        ReconcilingLine => throw new InvalidOperationException($"{message}; actual=ReconcilingLine"),
        StoppedLine => throw new InvalidOperationException($"{message}; actual=StoppedLine"),
        null => throw new InvalidOperationException($"{message}; actual=null"),
    };

    public static ExecutingMovement Executing(LineState state, string message) => state switch
    {
        ExecutingMovement executing => executing,
        UninitializedLine => throw new InvalidOperationException($"{message}; actual=UninitializedLine"),
        ReadyLine => throw new InvalidOperationException($"{message}; actual=ReadyLine"),
        ReconcilingLine => throw new InvalidOperationException($"{message}; actual=ReconcilingLine"),
        StoppedLine => throw new InvalidOperationException($"{message}; actual=StoppedLine"),
        null => throw new InvalidOperationException($"{message}; actual=null"),
    };

    public static ReconcilingLine Reconciling(LineState state, string message) => state switch
    {
        ReconcilingLine reconciling => reconciling,
        UninitializedLine => throw new InvalidOperationException($"{message}; actual=UninitializedLine"),
        ReadyLine => throw new InvalidOperationException($"{message}; actual=ReadyLine"),
        ExecutingMovement => throw new InvalidOperationException($"{message}; actual=ExecutingMovement"),
        StoppedLine => throw new InvalidOperationException($"{message}; actual=StoppedLine"),
        null => throw new InvalidOperationException($"{message}; actual=null"),
    };

    public static FieldStateSnapshot Read(ReadFieldStateOutcome outcome, string message) => outcome switch
    {
        FieldStateRead(var snapshot) => snapshot,
        FieldStateTimedOut => throw new InvalidOperationException($"{message}; actual=FieldStateTimedOut"),
        FieldStateDisconnected => throw new InvalidOperationException($"{message}; actual=FieldStateDisconnected"),
        FieldStateInvalidResponse => throw new InvalidOperationException($"{message}; actual=FieldStateInvalidResponse"),
        null => throw new InvalidOperationException($"{message}; actual=null"),
    };

    public static void Accepted(FieldWriteOutcome outcome, string message)
    {
        switch (outcome)
        {
            case FieldWriteAccepted:
                return;
            case FieldWriteRejected:
                throw new InvalidOperationException($"{message}; actual=FieldWriteRejected");
            case FieldWriteTimedOut:
                throw new InvalidOperationException($"{message}; actual=FieldWriteTimedOut");
            case FieldWriteDisconnected:
                throw new InvalidOperationException($"{message}; actual=FieldWriteDisconnected");
            case FieldWriteInvalidResponse:
                throw new InvalidOperationException($"{message}; actual=FieldWriteInvalidResponse");
            case null:
                throw new InvalidOperationException($"{message}; actual=null");
        }
    }

    public static void Rejected(FieldWriteOutcome outcome, string message)
    {
        if (outcome is not FieldWriteRejected)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void ReadInvalid(ReadFieldStateOutcome outcome, string message)
    {
        if (outcome is not FieldStateInvalidResponse)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void ReadDisconnected(ReadFieldStateOutcome outcome, string message)
    {
        if (outcome is not FieldStateDisconnected)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void ReadTimedOut(ReadFieldStateOutcome outcome, string message)
    {
        if (outcome is not FieldStateTimedOut)
        {
            throw new InvalidOperationException(message);
        }
    }
}
