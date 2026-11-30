using System.Text.Json;
using Erp.Api.Dtos;
using Erp.Api.Interfaces;

namespace Erp.Api.Services;

// ASSETS-deep P7 — offline field-service synchronization (036). The batch is the unit:
// every mutation carries a client-generated id consumed EXACTLY once (a receipt row in
// field_sync_conflicts is the ledger); a mutation whose base no longer matches the server
// (concurrent edit) is stored as a conflict keeping BOTH versions — never last-write-wins on
// controlled fields (AC2). Sync re-authorizes server-side: the caller needs swo:write and a
// resolved tenant context or the batch is blocked with an actionable error (AC3).
public sealed class FieldSyncService(
    IFieldOpsRepository repo, IServiceBackboneRepository backbone, INumberSeries numbers,
    IAuditRepository audit, EntityContext ec) : IFieldSyncService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public (object? data, string? code, string? message) UploadBatch(CurrentUser user, CreateFieldSyncBatchRequest request)
    {
        // AC3: expired/absent permissions block sync with an actionable client error —
        // resolved HERE (server-side reauthorization on sync), never trusted from the device
        if (!user.Has("swo:write"))
            return (null, "SYNC_PERMISSION_EXPIRED",
                "Field sync blocked: your work-order permission (swo:write) is missing or expired — re-authenticate or contact the back office.");

        var err = Guards.Check(request.DeviceId, "DeviceId")
            ?? (request.Mutations.Count == 0 ? "At least one queued mutation is required." : null);
        if (err is not null) return (null, "VALIDATION_ERROR", err);

        var applied = 0;
        var duplicates = 0;
        var conflicts = new List<object>();
        foreach (var mutation in request.Mutations)
        {
            if (Guards.Check(mutation.ClientMutationId, "ClientMutationId") is { } idError)
                return (null, "VALIDATION_ERROR", idError);
            // AC1: at most once — any prior receipt (applied OR conflict) consumes the client id
            if (repo.FindClientMutation(mutation.ClientMutationId) is not null)
            {
                duplicates++;
                continue;
            }

            if (mutation.EntityType == "work_order")
            {
                var wo = backbone.FindWorkOrder(mutation.EntityId);
                if (wo is null)
                {
                    RecordReceipt(mutation, user, applied: false,
                        clientJson: JsonSerializer.Serialize(mutation.Payload, Json),
                        serverJson: JsonSerializer.Serialize(new { status = "not_found" }, Json));
                    conflicts.Add(ProjConflict(mutation,
                        clientJson: JsonSerializer.Serialize(mutation.Payload, Json),
                        serverJson: new Dictionary<string, object?> { ["status"] = "not_found" }));
                    continue;
                }
                if (wo.Status.ToString() == mutation.BaseStatus)
                {
                    // base matches the server → apply the controlled-field update (payload
                    // values arrive as JsonElement — bound by System.Text.Json)
                    if (mutation.Payload.TryGetValue("requestedWork", out var requestedWork)
                        && requestedWork is JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } je
                        && je.GetString() is { Length: > 0 } text)
                        repo.SetWorkOrderRequestedWork(wo, text);
                    var serverVersion = ServerVersion(wo);
                    RecordReceipt(mutation, user, applied: true,
                        clientJson: JsonSerializer.Serialize(mutation.Payload, Json),
                        serverJson: JsonSerializer.Serialize(serverVersion, Json));
                    applied++;
                }
                else
                {
                    // AC2: concurrent server edit → keep BOTH versions for authorized resolution
                    var serverVersion = ServerVersion(wo);
                    RecordReceipt(mutation, user, applied: false,
                        clientJson: JsonSerializer.Serialize(mutation.Payload, Json),
                        serverJson: JsonSerializer.Serialize(serverVersion, Json));
                    conflicts.Add(ProjConflict(mutation,
                        clientJson: JsonSerializer.Serialize(mutation.Payload, Json),
                        serverJson: serverVersion));
                }
            }
            else
            {
                return (null, "VALIDATION_ERROR",
                    $"EntityType {mutation.EntityType} is not a configured offline-capture entity (036 bounded scope).");
            }
        }

        var batchId = numbers.Next("FSB");
        var batch = new FieldSyncBatch(batchId, ec.TenantId, ec.EntityId, request.DeviceId, user.Id,
            request.Mutations.Count, applied, duplicates, conflicts.Count,
            conflicts.Count > 0 ? FieldSyncBatchStatus.Partial : FieldSyncBatchStatus.Committed,
            user.Id, DateTimeOffset.UtcNow);
        repo.AddBatch(batch);
        audit.Log(user, "field-sync", "field_sync_batch", batch.Id,
            $"Device {request.DeviceId}: {applied} applied, {duplicates} duplicate, {conflicts.Count} conflicted of {request.Mutations.Count}");
        repo.Save();
        return (new
        {
            batch.Id, batch.DeviceId, batch.MutationCount, batch.AppliedCount,
            batch.DuplicateCount, batch.ConflictCount, status = batch.Status.ToString(),
            conflicts,
        }, null, null);
    }

    public object Batches() => repo.AllBatches().Select(b => new
    {
        b.Id, b.DeviceId, b.ActorId, b.MutationCount, b.AppliedCount, b.DuplicateCount,
        b.ConflictCount, status = b.Status.ToString(), b.CreatedAt,
    }).ToList();

    private object ServerVersion(WorkOrder wo) => new
    {
        id = wo.Id, status = wo.Status.ToString(), wo.RequestedWork, wo.CompletedAt,
    };

    // every processed mutation writes its receipt row — the at-most-once ledger (AC1);
    // Applied=false rows are the conflicts the sync worklist resolves (AC2). The PK carries
    // the tenant/entity scope (M-5): cross-tenant clientMutationId collisions can never 23505
    private void RecordReceipt(SyncMutationRequest mutation, CurrentUser user, bool applied,
        string clientJson, string serverJson) =>
        repo.AddConflict(new FieldSyncConflict($"fsr:{ec.TenantId}:{ec.EntityId}:{mutation.ClientMutationId}",
            ec.TenantId, ec.EntityId, "ledger", mutation.ClientMutationId, mutation.EntityType,
            mutation.EntityId, clientJson, serverJson, applied, DateTimeOffset.UtcNow));

    private static object ProjConflict(SyncMutationRequest mutation, string clientJson, object serverJson) => new
    {
        clientMutationId = mutation.ClientMutationId, entityType = mutation.EntityType,
        entityId = mutation.EntityId,
        clientVersion = new { mutation.BaseStatus, mutation.CapturedAt,
            payload = JsonSerializer.Deserialize<Dictionary<string, object?>>(clientJson, Json) },
        serverVersion = serverJson,
    };
}
