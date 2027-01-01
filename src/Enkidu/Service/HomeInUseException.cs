namespace Enkidu.Service;

/// <summary>Another service holds the home folder.</summary>
internal sealed class HomeInUseException(string message) : IOException(message);
