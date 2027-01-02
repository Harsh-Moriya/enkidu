namespace Enkidu.Core.Extensions;

/// <summary>What an extension's library holds one public class of, which is made and asked to register when the service starts.</summary>
public interface IEnkiduExtension
{
    void Register(ExtensionHost host);
}
