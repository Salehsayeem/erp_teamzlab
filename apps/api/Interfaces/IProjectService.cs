using Erp.Api.Dtos;

namespace Erp.Api.Interfaces;

public interface IProjectService
{
    object List(ProjectStatus? status);
    (object? data, string? code, string? message) Create(CurrentUser user, CreateProjectRequest request);
    (object? data, string? code, string? message) AddTask(CurrentUser user, string projectId, CreateTaskRequest request);
    (object? data, string? code, string? message) CompleteTask(CurrentUser user, string projectId, string taskId, decimal hoursActual);
    (object? data, string? code, string? message) Close(CurrentUser closer, string projectId);
    // P4 002ext/019ext: lifecycle machine with guard codes, closure waiver, distinct reopen
    (object? data, string? code, string? message) Transition(CurrentUser user, string projectId, ProjectStatus to);
    (object? data, string? code, string? message) GrantWaiver(CurrentUser grantor, string projectId, ClosureWaiverRequest request);
    (object? data, string? code, string? message) GetWaiver(string projectId);
    (object? data, string? code, string? message) Reopen(CurrentUser reopener, string projectId, ReopenProjectRequest request);
}
