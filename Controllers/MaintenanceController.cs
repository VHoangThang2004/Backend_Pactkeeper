using System.Security.Claims;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Utils;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/admin/maintenance")]
[SkipClientVersionGate]
public class MaintenanceController : ControllerBase
{
    private readonly IMaintenanceWorkflowService _workflowService;

    public MaintenanceController(IMaintenanceWorkflowService workflowService)
    {
        _workflowService = workflowService;
    }

    [HttpGet("status")]
    [RequirePermission("balance.view", "balance.manage", "server.killswitch", "dashboard.view")]
    public async Task<ActionResult<MaintenanceStatusResponseDto>> GetStatus()
    {
        var status = await _workflowService.GetCurrentStatusAsync();
        return Ok(status);
    }

    [HttpGet("history")]
    [RequirePermission("balance.view", "balance.manage", "server.killswitch", "dashboard.view")]
    public async Task<ActionResult<List<MaintenanceCycle>>> GetHistory([FromQuery] int limit = 20)
    {
        var history = await _workflowService.GetMaintenanceHistoryAsync(limit);
        return Ok(history);
    }

    [HttpPost("schedule")]
    [RequirePermission("balance.manage", "server.killswitch")]
    public async Task<IActionResult> Schedule([FromBody] ScheduleMaintenanceDto dto)
    {
        try
        {
            var cycle = await _workflowService.ScheduleMaintenanceAsync(dto, GetActorUsername());
            return Ok(cycle);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("{cycleId}/start-drain")]
    [RequirePermission("balance.manage", "server.killswitch")]
    public async Task<IActionResult> StartDrain(string cycleId)
    {
        try
        {
            var cycle = await _workflowService.StartDrainAsync(cycleId, GetActorUsername());
            return Ok(cycle);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("{cycleId}/force-kick")]
    [RequirePermission("balance.manage", "server.killswitch")]
    public async Task<IActionResult> ForceKick(string cycleId)
    {
        try
        {
            var cycle = await _workflowService.ForceKickAndEnterMaintenanceAsync(cycleId, GetActorUsername());
            return Ok(cycle);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("{cycleId}/publish-patch")]
    [RequirePermission("balance.manage", "server.killswitch")]
    public async Task<ActionResult<PublishMaintenancePatchResultDto>> PublishPatch(
        string cycleId,
        [FromBody] PublishMaintenancePatchDto dto)
    {
        try
        {
            var result = await _workflowService.PublishPatchDuringMaintenanceAsync(cycleId, dto, GetActorUsername());
            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("{cycleId}/launch")]
    [RequirePermission("balance.manage", "server.killswitch")]
    public async Task<IActionResult> LaunchServer(string cycleId)
    {
        try
        {
            var cycle = await _workflowService.LaunchServerAsync(cycleId, GetActorUsername());
            return Ok(cycle);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [HttpPost("{cycleId}/cancel")]
    [RequirePermission("balance.manage", "server.killswitch")]
    public async Task<IActionResult> Cancel(string cycleId)
    {
        try
        {
            var cycle = await _workflowService.CancelScheduleAsync(cycleId, GetActorUsername());
            return Ok(cycle);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    private string GetActorUsername() =>
        User.Identity?.Name
        ?? User.FindFirst(ClaimTypes.Name)?.Value
        ?? User.FindFirst("unique_name")?.Value
        ?? "Admin";
}
