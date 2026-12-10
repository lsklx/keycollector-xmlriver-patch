using System;

public sealed class ProviderException : Exception
{
	public readonly int Code;

	public ProviderException(int code)
		: base("XMLRiver: code " + code)
	{
		Code = code;
	}
}
