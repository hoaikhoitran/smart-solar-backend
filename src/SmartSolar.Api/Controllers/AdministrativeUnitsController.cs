using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SmartSolar.Api.Contracts;
using SmartSolar.Api.Extensions;
using SmartSolar.Modules.AdministrativeUnits;

namespace SmartSolar.Api.Controllers;

/// <summary>
/// Public (anonymous) reads of the official administrative catalog for address dropdowns: provinces and communes of a province (current
/// catalog only). Reference data that only
/// the controlled CLI import changes, so responses may be cached for an hour.
/// </summary>
[ApiController]
[Route("api/administrative-units")]
[AllowAnonymous]
[EnableRateLimiting(RateLimitingExtensions.CatalogReadPolicy)]
public sealed class AdministrativeUnitsController(AdministrativeUnitQueries queries) : OperationResultControllerBase
{
    private const int CacheSeconds = 3600;

    /// <summary>GET /api/administrative-units/provinces — provinces in force.</summary>
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<System.Collections.Generic.IReadOnlyList<SmartSolar.Modules.AdministrativeUnits.ProvinceView>>), StatusCodes.Status200OK)]
    [HttpGet("provinces")]
    [ResponseCache(Duration = CacheSeconds, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> Provinces(CancellationToken cancellationToken)
        => base.Ok(ApiResponse<IReadOnlyList<ProvinceView>>.Success(await queries.ProvincesAsync(cancellationToken), HttpContext.GetTraceId()));

    /// <summary>GET /api/administrative-units/communes?provinceCode=79[&amp;q=thu duc][&amp;unitType=WARD] — communes in force, by name.</summary>
    [ProducesResponseType(typeof(SmartSolar.Api.Contracts.ApiResponse<System.Collections.Generic.IReadOnlyList<SmartSolar.Modules.AdministrativeUnits.CommuneView>>), StatusCodes.Status200OK)]
    [HttpGet("communes")]
    [ResponseCache(Duration = CacheSeconds, Location = ResponseCacheLocation.Any)]
    public async Task<IActionResult> Communes([FromQuery] string? provinceCode, [FromQuery] string? q, [FromQuery] string? unitType, CancellationToken cancellationToken)
        => Respond(await queries.CommunesAsync(provinceCode, q, unitType, cancellationToken));

    // 2026-12-14: GET /api/administrative-units/legacy-lookup was removed (current administrative catalog only).
}
