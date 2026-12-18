# Tracing test findings

Tested on 18 December 2026 with the code in [`spikes/observability`](../../spikes/observability).

## Recommendation

Use **OpenTelemetry** in the app, and change only where it sends data:

| | AWS | Home lab |
| --- | --- | --- |
| Traces | X-Ray's OpenTelemetry endpoint, stored in our own CloudWatch log group | Grafana, or anything else that accepts OpenTelemetry |
| Logs | Written to the console as JSON and collected by CloudWatch, with the trace ID on each line | Sent with the traces |
| Metrics | The ones Lambda already provides | Sent with the traces |

The same build ran in the real Lambda image and in an ordinary container. Only environment variables changed.

Don't use the AWS X-Ray SDK. It went into [maintenance mode](https://docs.aws.amazon.com/xray/latest/devguide/xray-sdk-daemon-timeline.html) in February 2026, AWS recommends OpenTelemetry instead, and it would need replacing for the home lab.

**It also works with the real X-Ray.** All 6 test traces arrived complete in London. The app ran in the Lambda image on a PC, so an actual deployed Lambda is still to be checked.

## Results

| Check | Lambda image | Ordinary container |
| --- | --- | --- |
| One trace covers the request, our own step, the call to a price source and the database query | Request and database confirmed in the data sent | All confirmed in Grafana |
| Logs carry the trace ID | Yes | Yes, and Grafana links them |
| Metrics arrive | Not sent, by design | Yes |
| API key in a price source's address is hidden in traces | Yes | Yes |
| Values in database queries are left out | Yes | Yes |
| Traces are sent before Lambda answers | 6 of 6; **0 of 6 without our fix** | Not needed |

The Lambda results above used a stand-in for X-Ray. I then repeated the test with the real one:

- 6 requests gave 6 complete traces, with 25 entries and no broken links between them.
- No API keys or database values were stored.
- The traces could be searched in CloudWatch Logs Insights.
- The temporary log group has been deleted.

Sending before each answer added about 2ms with the stand-in. With the real X-Ray, requests took about 70ms in total, sent from a PC over the internet. I'd expect less from a Lambda in London, but haven't measured it.

## What to watch for

- **Lambda freezes the app once it has answered.** Traces waiting to be sent can arrive late or be lost. A small piece of code sends them as each request ends, for at most 2 seconds.
- **X-Ray needs signed requests.** OpenTelemetry for .NET doesn't sign them, so we need about 50 lines of our own. The exporter uses .NET's synchronous `Send`, so signing only in `SendAsync` would send unsigned requests.
- **Lambda's own calls get traced too.** Its library fetches each request over HTTP, and those calls made up 24 of 49 entries in the first real test. A filter removes them.
- **Failures are silent.** My first attempt sent nothing and showed no error, because the exporter ignored the trace-specific address setting. Use `OTEL_EXPORTER_OTLP_ENDPOINT` and `OTEL_EXPORTER_OTLP_HEADERS`, and check that a trace arrives after each deployment.
- **Keep Lambda's "active tracing" off.** It records in X-Ray's older format, which would [split each trace](https://docs.aws.amazon.com/AmazonCloudWatch/latest/monitoring/CloudWatch-Transaction-Search-custom-log-group.html) across two places.
- **Incoming addresses aren't masked in logs.** Keep `Microsoft.AspNetCore` logging at `Warning`, and never put secrets in our own API's query strings.
- **SNS doesn't join traces up by itself.** In milestone 5, send the trace ID as a message attribute and continue the trace in the channel Lambda. I haven't tested this.

## Cost

Storing traces in our own log group works in London and doesn't need any account-wide setting. They're charged as CloudWatch logs, where the first 5GB a month is free. One test request took about 4KB once stored, so 10,000 requests a month would use about 40MB. I couldn't confirm London prices beyond the free allowance.

## At home

I tested with Grafana's all-in-one container, which used about 440MB of memory. Grafana [describes it](https://grafana.com/docs/opentelemetry/docker-lgtm/) as being for development, demos and testing. Choose the long-term option at the move, because the app won't need to change. SigNoz and OpenObserve also accept OpenTelemetry.

## Other options

| Option | Why not |
| --- | --- |
| AWS X-Ray SDK | In maintenance mode, and AWS only |
| AWS's OpenTelemetry Lambda layer | Adds an AWS-only part around the app, where our own setup runs the same in both places. Not tested |
| OpenTelemetry Collector | Adds another process to run. Worth a second look at home |
| CloudWatch Transaction Search | Changes tracing for the whole AWS account. Our own log group does the job |

## Suggested design changes

- Add tracing to version one, set up in `Pounce.Core` and used by the API and every Lambda.
- Add a traces log group to the AWS stack with 14 days' retention, and let each Lambda write only to it.
- Never record keys, tokens, webhook addresses, email addresses or sign-in details in traces.
- Record each price check's source, shop, result and cost, but not who is watching.

## Running it again

From `spikes/observability`, with Docker running:

```powershell
dotnet publish -c Release -o out
docker compose up -d
python check.py
docker compose down
```

Grafana is at `http://localhost:3000` while it runs.

To use the real X-Ray, create the `/pounce/spike-spans` log group, put temporary AWS credentials in your shell, and add `compose.aws.yaml`:

```powershell
docker compose -f compose.yaml -f compose.aws.yaml up -d db home lambda
```
