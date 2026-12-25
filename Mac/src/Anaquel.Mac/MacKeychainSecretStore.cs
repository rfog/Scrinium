using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Anaquel.Mac;

/// <summary>Stores provider credentials as generic passwords in the user's macOS login Keychain.</summary>
internal sealed class MacKeychainSecretStore
{
    private const string DefaultService = "com.rfog.Scrinium.ai";
    private const string Account = "ScriniumMac";
    private readonly string _service;
    private readonly IntPtr _keychainOverrideForTesting;

    internal MacKeychainSecretStore()
    {
        _service = ResolveServiceName(Environment.GetEnvironmentVariable("SCRINIUM_MAC_DATA_DIR"));
    }

    private MacKeychainSecretStore(IntPtr keychainOverrideForTesting)
        : this(keychainOverrideForTesting, null) { }

    private MacKeychainSecretStore(IntPtr keychainOverrideForTesting, string? dataDirectoryOverrideForTesting)
    {
        if (keychainOverrideForTesting == IntPtr.Zero) throw new ArgumentException("Se esperaba un llavero dedicado.", nameof(keychainOverrideForTesting));
        _keychainOverrideForTesting = keychainOverrideForTesting;
        _service = ResolveServiceName(dataDirectoryOverrideForTesting);
    }

    internal static string ResolveServiceName(string? dataDirectoryOverride)
    {
        if (string.IsNullOrWhiteSpace(dataDirectoryOverride)) return DefaultService;
        var profilePath = Path.GetFullPath(dataDirectoryOverride);
        var profileHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profilePath))).ToLowerInvariant();
        return DefaultService + ".profile." + profileHash;
    }

    public string? Get(string provider)
    {
        EnsureSupported(provider);
        using var query = CreateScopedQuery(provider);
        Native.SetBoolean(query.Handle, Native.KSecReturnData, Native.KCfBooleanTrue);
        Native.SetConstant(query.Handle, Native.KSecMatchLimit, Native.KSecMatchLimitOne);

        var status = Native.SecItemCopyMatching(query.Handle, out var result);
        if (status == Native.ErrSecItemNotFound) return null;
        if (status != Native.ErrSecSuccess)
            throw new IOException($"No se pudo leer la clave de {provider} del Llavero de macOS (Security {status}).");

        using var data = new CfRef(result);
        var length = Native.CFDataGetLength(data.Handle);
        if (length <= 0) return null;
        if (length > 64 * 1024) throw new IOException("La clave guardada en el Llavero supera el tamaño admitido.");

        var bytes = new byte[(int)length];
        Marshal.Copy(Native.CFDataGetBytePtr(data.Handle), bytes, 0, bytes.Length);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException ex) { throw new IOException("La clave guardada en el Llavero no es texto UTF-8 válido.", ex); }
        finally { Array.Clear(bytes); }
    }

    public void Set(string provider, string? value)
    {
        EnsureSupported(provider);
        if (string.IsNullOrWhiteSpace(value)) { Delete(provider); return; }

        var password = Encoding.UTF8.GetBytes(value.Trim());
        if (password.Length > 64 * 1024)
        {
            Array.Clear(password);
            throw new ArgumentOutOfRangeException(nameof(value), "La clave no puede superar 64 KiB en UTF-8.");
        }

        try
        {
            using var data = CreateData(password);
            using var item = CreateAddAttributes(provider, data.Handle, _keychainOverrideForTesting, _service);

            var status = Native.SecItemAdd(item.Handle, IntPtr.Zero);
            if (status == Native.ErrSecDuplicateItem)
            {
                using var query = CreateScopedQuery(provider);
                using var attributes = CreateDictionary();
                Native.SetConstant(attributes.Handle, Native.KSecValueData, data.Handle);
                status = Native.SecItemUpdate(query.Handle, attributes.Handle);
            }
            if (status != Native.ErrSecSuccess)
                throw new IOException($"El Llavero de macOS rechazó la clave de {provider} (Security {status}).");
        }
        finally { Array.Clear(password); }
    }

    public void Delete(string provider)
    {
        EnsureSupported(provider);
        using var query = CreateScopedQuery(provider);
        var status = Native.SecItemDelete(query.Handle);
        if (status != Native.ErrSecSuccess && status != Native.ErrSecItemNotFound)
            throw new IOException($"No se pudo quitar la clave de {provider} del Llavero de macOS (Security {status}).");
    }

    private static void EnsureSupported(string provider)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("El Llavero está disponible en macOS.");
        if (provider is not (Scrinium.Ai.LlmClientFactory.LmStudio or Scrinium.Ai.LlmClientFactory.Gemini or Scrinium.Ai.LlmClientFactory.Claude or MacDevonthinkService.TokenSecret or Scrinium.Core.VerifyServer.PasswordSecret))
            throw new ArgumentOutOfRangeException(nameof(provider), "Proveedor de IA no reconocido.");
    }

    private CfRef CreateScopedQuery(string provider)
        => CreateQuery(provider, _keychainOverrideForTesting, _service);

    private static CfRef CreateQuery(string provider)
        => CreateQuery(provider, IntPtr.Zero, DefaultService);

    private static CfRef CreateQuery(string provider, IntPtr keychainReference, string service)
    {
        var query = CreateDictionary();
        try
        {
            Native.SetConstant(query.Handle, Native.KSecClass, Native.KSecClassGenericPassword);
            Native.SetString(query.Handle, Native.KSecAttrService, service);
            Native.SetString(query.Handle, Native.KSecAttrAccount, Account + "." + provider);
            if (keychainReference != IntPtr.Zero)
            {
                using var searchList = CreateKeychainArray(keychainReference);
                Native.SetConstant(query.Handle, Native.KSecMatchSearchList, searchList.Handle);
            }
            return query;
        }
        catch { query.Dispose(); throw; }
    }

    private static CfRef CreateAddAttributes(string provider, IntPtr data, IntPtr keychainReference, string service)
    {
        var attributes = CreateQuery(provider, keychainReference, service);
        try
        {
            Native.SetConstant(attributes.Handle, Native.KSecValueData, data);
            if (keychainReference != IntPtr.Zero)
                Native.SetConstant(attributes.Handle, Native.KSecUseKeychain, keychainReference);
            return attributes;
        }
        catch { attributes.Dispose(); throw; }
    }

    private static CfRef CreateAddAttributes(string provider, IntPtr data, IntPtr keychainReference)
        => CreateAddAttributes(provider, data, keychainReference, DefaultService);

    private static CfRef CreateKeychainArray(IntPtr keychainReference)
    {
        var values = Marshal.AllocHGlobal(IntPtr.Size);
        try
        {
            Marshal.WriteIntPtr(values, keychainReference);
            return new CfRef(Native.CFArrayCreate(IntPtr.Zero, values, 1, Native.KCfTypeArrayCallBacks));
        }
        finally { Marshal.FreeHGlobal(values); }
    }

    private static CfRef CreateDictionary() => new(Native.CFDictionaryCreateMutable(
        IntPtr.Zero, 0, Native.KCfTypeDictionaryKeyCallBacks, Native.KCfTypeDictionaryValueCallBacks));

    private static CfRef CreateData(byte[] bytes)
    {
        var memory = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, memory, bytes.Length);
            return new CfRef(Native.CFDataCreate(IntPtr.Zero, memory, bytes.Length));
        }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, memory, bytes.Length);
            Marshal.FreeHGlobal(memory);
        }
    }

    private sealed class CfRef(IntPtr handle) : IDisposable
    {
        public IntPtr Handle { get; private set; } = handle != IntPtr.Zero ? handle : throw new IOException("CoreFoundation no pudo reservar memoria para el Llavero.");
        public void Dispose()
        {
            var value = Handle;
            Handle = IntPtr.Zero;
            if (value != IntPtr.Zero) Native.CFRelease(value);
        }
    }

    private static class Native
    {
        private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
        private const string CoreFoundationFramework = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        private static readonly IntPtr SecurityLibrary = NativeLibrary.Load(SecurityFramework);
        private static readonly IntPtr CoreFoundationLibrary = NativeLibrary.Load(CoreFoundationFramework);

        internal static readonly IntPtr KSecClass = ExportedConstant(SecurityLibrary, "kSecClass");
        internal static readonly IntPtr KSecClassGenericPassword = ExportedConstant(SecurityLibrary, "kSecClassGenericPassword");
        internal static readonly IntPtr KSecAttrService = ExportedConstant(SecurityLibrary, "kSecAttrService");
        internal static readonly IntPtr KSecAttrAccount = ExportedConstant(SecurityLibrary, "kSecAttrAccount");
        internal static readonly IntPtr KSecValueData = ExportedConstant(SecurityLibrary, "kSecValueData");
        internal static readonly IntPtr KSecReturnData = ExportedConstant(SecurityLibrary, "kSecReturnData");
        internal static readonly IntPtr KSecMatchLimit = ExportedConstant(SecurityLibrary, "kSecMatchLimit");
        internal static readonly IntPtr KSecMatchLimitOne = ExportedConstant(SecurityLibrary, "kSecMatchLimitOne");
        internal static readonly IntPtr KSecMatchSearchList = ExportedConstant(SecurityLibrary, "kSecMatchSearchList");
        internal static readonly IntPtr KSecUseKeychain = ExportedConstant(SecurityLibrary, "kSecUseKeychain");
        internal static readonly IntPtr KCfBooleanTrue = ExportedConstant(CoreFoundationLibrary, "kCFBooleanTrue");
        internal static readonly IntPtr KCfTypeDictionaryKeyCallBacks = NativeLibrary.GetExport(CoreFoundationLibrary, "kCFTypeDictionaryKeyCallBacks");
        internal static readonly IntPtr KCfTypeDictionaryValueCallBacks = NativeLibrary.GetExport(CoreFoundationLibrary, "kCFTypeDictionaryValueCallBacks");
        internal static readonly IntPtr KCfTypeArrayCallBacks = NativeLibrary.GetExport(CoreFoundationLibrary, "kCFTypeArrayCallBacks");
        internal const int ErrSecSuccess = 0;
        internal const int ErrSecDuplicateItem = -25299;
        internal const int ErrSecItemNotFound = -25300;

        internal static void SetString(IntPtr dictionary, IntPtr key, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value + "\0");
            var memory = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, memory, bytes.Length);
                using var stringValue = new CfRef(CFStringCreateWithCString(IntPtr.Zero, memory, 0x08000100));
                CFDictionarySetValue(dictionary, key, stringValue.Handle);
            }
            finally
            {
                Marshal.Copy(new byte[bytes.Length], 0, memory, bytes.Length);
                Marshal.FreeHGlobal(memory);
                Array.Clear(bytes);
            }
        }

        internal static void SetConstant(IntPtr dictionary, IntPtr key, IntPtr value) => CFDictionarySetValue(dictionary, key, value);
        internal static void SetBoolean(IntPtr dictionary, IntPtr key, IntPtr value) => CFDictionarySetValue(dictionary, key, value);

        private static IntPtr ExportedConstant(IntPtr library, string name)
        {
            var address = NativeLibrary.GetExport(library, name);
            var value = Marshal.ReadIntPtr(address);
            return value != IntPtr.Zero ? value : throw new IOException($"No se encontró la constante nativa {name}.");
        }

        [DllImport(SecurityFramework, EntryPoint = "SecItemCopyMatching")]
        internal static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

        [DllImport(SecurityFramework, EntryPoint = "SecItemAdd")]
        internal static extern int SecItemAdd(IntPtr attributes, IntPtr result);

        [DllImport(SecurityFramework, EntryPoint = "SecItemUpdate")]
        internal static extern int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

        [DllImport(SecurityFramework, EntryPoint = "SecItemDelete")]
        internal static extern int SecItemDelete(IntPtr query);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDictionaryCreateMutable")]
        internal static extern IntPtr CFDictionaryCreateMutable(IntPtr allocator, nint capacity, IntPtr keyCallbacks, IntPtr valueCallbacks);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDictionarySetValue")]
        internal static extern void CFDictionarySetValue(IntPtr dictionary, IntPtr key, IntPtr value);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDictionaryGetCount")]
        internal static extern nint CFDictionaryGetCount(IntPtr dictionary);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFArrayCreate")]
        internal static extern IntPtr CFArrayCreate(IntPtr allocator, IntPtr values, nint count, IntPtr callbacks);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFStringCreateWithCString")]
        internal static extern IntPtr CFStringCreateWithCString(IntPtr allocator, IntPtr bytes, uint encoding);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDataCreate")]
        internal static extern IntPtr CFDataCreate(IntPtr allocator, IntPtr bytes, nint length);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDataGetLength")]
        internal static extern nint CFDataGetLength(IntPtr data);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFDataGetBytePtr")]
        internal static extern IntPtr CFDataGetBytePtr(IntPtr data);

        [DllImport(CoreFoundationFramework, EntryPoint = "CFRelease")]
        internal static extern void CFRelease(IntPtr value);
    }
}
