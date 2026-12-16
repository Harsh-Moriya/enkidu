namespace Enkidu.Client;

/// <summary>A problem with the service, described for the person at the terminal.</summary>
internal sealed class ServiceException(string message) : Exception(message);
