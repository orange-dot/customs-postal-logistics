namespace CustomsPostalLogistics.PostalSorting.Tcp;

public sealed record PostalObservationCursor(ulong DeviceEpoch, ulong SourceSequence)
{
    public PostalSequenceDisposition Classify(ulong deviceEpoch, ulong sourceSequence)
    {
        if (deviceEpoch != DeviceEpoch)
        {
            return PostalSequenceDisposition.DeviceEpochChanged;
        }
        if (sourceSequence == SourceSequence)
        {
            return PostalSequenceDisposition.Duplicate;
        }
        if (sourceSequence < SourceSequence)
        {
            return PostalSequenceDisposition.Reordered;
        }
        return sourceSequence == SourceSequence + 1
            ? PostalSequenceDisposition.Applied
            : PostalSequenceDisposition.Gap;
    }
}
