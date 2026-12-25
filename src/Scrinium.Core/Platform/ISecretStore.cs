namespace Scrinium.Core.Platform;

/// <summary>Keys and tokens (AI keys, web password hash, DEVONthink token) kept in the safest place each system has: DPAPI, the Keychain, the Secret Service.</summary>
public interface ISecretStore
{
    bool Has(string name);
    string Get(string name);
    void Set(string name, string value);
    void Remove(string name);
}
