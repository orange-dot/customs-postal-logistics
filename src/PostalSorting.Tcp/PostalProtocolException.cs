namespace CustomsPostalLogistics.PostalSorting.Tcp;

public sealed class PostalProtocolException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
