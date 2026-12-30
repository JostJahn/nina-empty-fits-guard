using NINA.Core.Enum;

namespace NinaEmptyFits;

public enum RejectionAction { Report, Move, Delete }

internal sealed record Settings(
    bool Enabled, RejectionAction Action, string Destination, bool MarkDark,
    int MinimumStars, StarSensitivityEnum Sensitivity, NoiseReductionEnum NoiseReduction,
    double MinimumHfr, double MaximumHfr) {

    internal bool IsValid =>
        Enum.IsDefined(Action) && Enum.IsDefined(Sensitivity) &&
        Enum.IsDefined(NoiseReduction) && MinimumStars is >= 1 and <= 10000 &&
        double.IsFinite(MinimumHfr) && double.IsFinite(MaximumHfr) &&
        MinimumHfr >= 0 && MaximumHfr >= MinimumHfr &&
        (Action != RejectionAction.Move || (!string.IsNullOrWhiteSpace(Destination) && Path.IsPathFullyQualified(Destination)));
}

