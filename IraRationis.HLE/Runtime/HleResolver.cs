// /*
//  * @file HleResolver.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\HleResolver.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Runtime.Diagnostics;
using IraRationis.Loader.Imports;
using IraRationis.Loader.Imports.Models;
using IraRationis.PE.Models;

namespace IraRationis.HLE.Runtime;

public sealed class HleResolver(
    HleRegistry registry,
    HostPolicy host,
    IHostFunctionObserver? observer = null)
    : IImportResolver
{
    public ImportResolution? Resolve(
        string dll,
        ImportSymbol symbol)
    {
        var address = registry.Lookup(
            dll: dll,
            symbol: symbol.ToString());

        if (address.HasValue)
        {
            return new ImportResolution(
                Address: address.Value,
                Provenance: ImportProvenance.Hle);
        }

        address = host.Resolve(
            dll: dll,
            symbol: symbol);

        if (address.HasValue)
        {
            return new ImportResolution(
                Address: observer?.Observe(
                    library: dll,
                    symbol: symbol,
                    address: address.Value)
                ?? address.Value,
                Provenance: ImportProvenance.Host);
        }

        return null;
    }
}
