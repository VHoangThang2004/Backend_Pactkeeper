using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/admin/diagnostics")]
[RequirePermission("dashboard.view")]
[SkipClientVersionGate]
public class TechnicalDiagnosticsController : ControllerBase
{
    private readonly ITechnicalDiagnosticsService _diagnosticsService;

    public TechnicalDiagnosticsController(ITechnicalDiagnosticsService diagnosticsService)
    {
        _diagnosticsService = diagnosticsService;
    }

    [HttpGet("events")]
    public async Task<ActionResult<List<TechnicalDiagnosticEvent>>> GetEvents(
        [FromQuery] string? category = null,
        [FromQuery] string? severity = null,
        [FromQuery] string? search = null,
        [FromQuery] int limit = 100)
    {
        var events = await _diagnosticsService.GetEventsAsync(category, severity, search, limit);
        return Ok(events);
    }

    [HttpGet("summary")]
    public async Task<ActionResult<TechnicalDiagnosticsSummaryDto>> GetSummary([FromQuery] int hours = 24)
    {
        var summary = await _diagnosticsService.GetSummaryAsync(hours);
        return Ok(summary);
    }
}
