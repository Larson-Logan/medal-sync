using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MedalSync.Util;

namespace MedalSync.Config;

/// <summary>
/// The bytes written to config.json. Values computed from other settings, such as the mounted capture folder or the
/// expanded rclone path, are left out: they would go stale beside the settings they come from, and versions that do
/// not know them refuse the file. Other serializations of the configuration (review digests and verification
/// receipt bindings) keep using <see cref="Json.Serialize{T}"/> so their values do not change.
/// </summary>
internal static class ConfigFile
{
    private static readonly JsonSerializerOptions Options = new(Json.Options)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitComputed } },
    };

    public static byte[] Serialize(MedalSyncConfig config) => JsonSerializer.SerializeToUtf8Bytes(config, Options);

    /// <summary>A property that can neither be set nor passed to a constructor is computed, never saved.</summary>
    private static void OmitComputed(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object) return;
        for (int i = info.Properties.Count - 1; i >= 0; i--)
        {
            var property = info.Properties[i];
            if (property.Set is null && property.AssociatedParameter is null) info.Properties.RemoveAt(i);
        }
    }
}
