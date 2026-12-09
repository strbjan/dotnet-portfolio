using System.Net;
using System.Net.Http.Json;

namespace LabRelay;

public sealed class DeliveryWorker(TransportStore store,IHttpClientFactory clients,ILogger<DeliveryWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while(!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job=store.Take(DateTimeOffset.UtcNow);
                if(job is not null){await Deliver(job,stoppingToken);continue;}
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception e){log.LogError(e,"Failed to process the local outbox; the lease will permit recovery.");}
            await Task.Delay(250,stoppingToken);
        }
    }

    private async Task Deliver(Claim job,CancellationToken token)
    {
        string outcome,detail;var transient=false;
        try
        {
            using var client=clients.CreateClient("practice");
            using var response=await client.PostAsJsonAsync("practice/inbox",job.Message,Db.Json,token);
            var code=(int)response.StatusCode;
            if(response.IsSuccessStatusCode)
            {
                var ack=await response.Content.ReadFromJsonAsync<Ack>(Db.Json,token);
                if(ack?.MessageId==job.Message.MessageId&&ack.Outcome is "applied" or "already-applied")
                {
                    outcome=ack.Outcome;detail=outcome=="applied"?"Practice committed and acknowledged the report.":"Practice recognized this delivery; no second application.";
                }
                else{outcome="bad-ack";detail="Response was not a matching acknowledgement.";transient=true;}
            }
            else if(code>=500||response.StatusCode==HttpStatusCode.TooManyRequests)
            {outcome="unavailable";detail=$"Practice returned HTTP {code}. Delivery is retained.";transient=true;}
            else {outcome="rejected-by-practice";detail=$"Practice rejected this envelope (HTTP {code}). Operator review required.";}
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {outcome="ack-timeout";detail="No acknowledgement arrived; the practice might already have applied this delivery.";transient=true;}
        catch(HttpRequestException)
        {outcome="connection-error";detail="Could not confirm delivery over HTTP.";transient=true;}
        catch(System.Text.Json.JsonException)
        {outcome="bad-ack";detail="Practice did not return a readable acknowledgement.";transient=true;}
        store.Finish(job,outcome,detail,transient,DateTimeOffset.UtcNow);
    }
}
