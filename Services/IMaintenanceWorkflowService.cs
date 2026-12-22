using GameInventoryApi.DTOs;
using GameInventoryApi.Models;

namespace GameInventoryApi.Services;

public interface IMaintenanceWorkflowService
{
    Task<MaintenanceStatusResponseDto> GetCurrentStatusAsync();
    Task<List<MaintenanceCycle>> GetMaintenanceHistoryAsync(int limit = 20);
    Task<MaintenanceCycle> ScheduleMaintenanceAsync(ScheduleMaintenanceDto dto, string? adminUsername);
    Task<MaintenanceCycle> StartDrainAsync(string cycleId, string? adminUsername);
    Task<MaintenanceCycle> ForceKickAndEnterMaintenanceAsync(string cycleId, string? adminUsername);
    Task<PublishMaintenancePatchResultDto> PublishPatchDuringMaintenanceAsync(string cycleId, PublishMaintenancePatchDto dto, string? adminUsername);
    Task<MaintenanceCycle> LaunchServerAsync(string cycleId, string? adminUsername);
    Task<MaintenanceCycle> CancelScheduleAsync(string cycleId, string? adminUsername);
    Task ProcessScheduledTransitionsAsync(CancellationToken cancellationToken = default);
}
