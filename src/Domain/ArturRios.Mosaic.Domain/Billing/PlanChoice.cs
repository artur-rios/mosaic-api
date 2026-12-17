using ArturRios.Mosaic.Domain.Enums;

namespace ArturRios.Mosaic.Domain.Billing;

/// <summary>A plan and its period, as one of the provider's prices sells it (<c>MOSAIC_MONETA_PRICE_IDS</c>).</summary>
public sealed record PlanChoice(Plan Plan, BillingPeriod Period);
