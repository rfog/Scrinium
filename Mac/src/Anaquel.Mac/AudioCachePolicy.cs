namespace Anaquel.Mac;

internal static class AudioCachePolicy
{
    internal static bool ShouldMirrorToConfiguredCache(bool isCleanAudio, bool cacheCleanAudio) =>
        !isCleanAudio || cacheCleanAudio;
}
