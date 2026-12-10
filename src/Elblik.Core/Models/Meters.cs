using System.Text.Json.Serialization;

namespace Elblik.Core.Models;

public sealed record Meter(
    string MeteringPointId,
    string? TypeOfMP,
    bool HasRelation,
    string? StreetName,
    string? BuildingNumber,
    string? Postcode,
    string? CityName,
    string? MeterReadingOccurrence,
    bool IsMovedOut
);

public sealed record MeterDetails(
    string MeteringPointId,
    string? TypeOfMP,
    string? EnergyTimeSeriesMeasureUnit,
    string? MeterReadingOccurrence,
    string? MeterNumber,
    string? StreetName,
    string? BuildingNumber,
    string? Postcode,
    string? CityName,
    string? BalanceSupplierName,
    string? ConsumerStartDate
);

public sealed record Charge(
    string? PriceId,
    string? Name,
    string? Description,
    string? Owner,
    string? ValidFromDate,
    string? ValidToDate,
    string? PeriodType,
    decimal Price,
    int Quantity
);

public sealed record TariffPrice(string? Position, decimal Price);

public sealed record Tariff(
    string? PriceId,
    string? Name,
    string? Description,
    string? Owner,
    string? ValidFromDate,
    string? ValidToDate,
    string? PeriodType,
    IReadOnlyList<TariffPrice>? Prices
);

public sealed record Charges(
    string MeteringPointId,
    IReadOnlyList<Charge>? Subscriptions,
    IReadOnlyList<Tariff>? Tariffs,
    IReadOnlyList<Charge>? Fees
);

public sealed record MeterResult<T>(string Id, bool Success, int ErrorCode, T? Result);

internal sealed record Envelope<T>(T? Result);
