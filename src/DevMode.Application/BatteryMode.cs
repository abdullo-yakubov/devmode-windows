using DevMode.Domain;

namespace DevMode.Application;

/// <summary>
/// Режим от батареи (идея из Linux: TLP и power-profiles-daemon). Отключил зарядку —
/// DevMode включает профиль «Батарея» и урезает фон; подключил — всё возвращается.
/// Чистая логика без Windows: агент раз в 5 секунд передаёт сюда состояние питания.
///
/// Правила:
///   - включается, только если от батареи ноутбук работает дольше 30 секунд
///     (кабель могли задеть или переткнуть);
///   - не накладывается на другой режим: если режим уже включён тобой или авто-режимом, ничего не делает;
///   - выключает только тот режим, который включил сам;
///   - если ты выключил его вручную, он ждёт, пока ноутбук снова побывает на зарядке.
/// </summary>
public sealed class BatteryModeDecider(TimeProvider clock)
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(30);

    private DateTimeOffset? _onBatterySince;
    private bool _suppressed;

    public AutoModeAction Next(PowerStatus power, Profile? batteryProfile, JournalSession? active)
    {
        ArgumentNullException.ThrowIfNull(power);
        var now = clock.GetUtcNow();

        if (power.Line != PowerLine.Battery)
        {
            _onBatterySince = null;
            if (power.Line == PowerLine.Charger)
            {
                _suppressed = false; // побывал на зарядке: следующее отключение снова включит режим
            }

            return active?.IsBattery == true && power.Line == PowerLine.Charger
                ? new AutoModeAction.Stop("ноутбук снова на зарядке")
                : new AutoModeAction.Nothing();
        }

        _onBatterySince ??= now;
        if (active is not null || batteryProfile is null || _suppressed || now - _onBatterySince < StartDelay)
        {
            return new AutoModeAction.Nothing();
        }

        return new AutoModeAction.Start(batteryProfile);
    }

    /// <summary>Вызывается, когда ты выключил режим от батареи вручную.</summary>
    public void SuppressUntilCharger() => _suppressed = true;
}
