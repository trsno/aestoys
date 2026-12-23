namespace Aestoys.Features.AltTab;

/// <summary>Turns wheel movement into steps: a touchpad sends many small amounts, a wheel 120 per notch.</summary>
internal struct WheelSteps
{
    private int _sum;

    /// <summary>-1 (up), 1 (down), or 0 while a step isn't complete.</summary>
    public int Turn(int delta)
    {
        if (_sum != 0 && delta > 0 != _sum > 0) _sum = 0;   // turned back
        _sum += delta;
        if (_sum is > -120 and < 120) return 0;
        int step = _sum > 0 ? -1 : 1;
        _sum = 0;
        return step;
    }
}
