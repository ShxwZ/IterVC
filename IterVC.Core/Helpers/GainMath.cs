namespace IterVC.Core.Helpers;

/// <summary>
/// Conversions between linear gain (what the audio engine and settings use) and decibels (what a
/// slider should move in). Loudness is perceived logarithmically: on a linear 0–300 % slider most of
/// the travel sits between -6 dB and +9.5 dB, so lowering barely sounds quieter and the quiet range
/// (-20 to -40 dB) is squeezed into the first few millimetres.
/// </summary>
public static class GainMath
{
    public static float LinearToDb(float linear, float minimumDb, float maximumDb) =>
        linear <= 0f || !float.IsFinite(linear)
            ? minimumDb
            : Math.Clamp(20f * MathF.Log10(linear), minimumDb, maximumDb);

    public static float DbToLinear(float db) => MathF.Pow(10f, db / 20f);

    /// <summary>
    /// Maps a slider position in dB to linear gain. The left end returns <paramref name="linearAtMinimum"/>
    /// (0 to mute) and the right end returns <paramref name="linearAtMaximum"/> exactly, so the
    /// slider's ends always land on round values.
    /// </summary>
    public static float SliderDbToLinear(
        float db, float minimumDb, float maximumDb, float linearAtMinimum, float linearAtMaximum)
    {
        if (!float.IsFinite(db) || db <= minimumDb) return linearAtMinimum;
        if (db >= maximumDb) return linearAtMaximum;
        return Math.Clamp(DbToLinear(db), Math.Min(linearAtMinimum, linearAtMaximum), linearAtMaximum);
    }
}
