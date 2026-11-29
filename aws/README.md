# Live stream on AWS (TASKS B41)

**Not tested on AWS yet.** Tested locally: the producer, the Lambda code against a fake
table, and `cfn-lint` on the template.

```text
scripts/stream_replay.py --kinesis -> Kinesis -> Lambda -> DynamoDB -> function URL -> Unity (L)
                                         └─> Firehose -> S3 bronze/
```

## Set up (Mac)

1. AWS account with MFA and a **budget alert**. An IAM user with MFA that may create
   CloudFormation, IAM roles, Kinesis, Firehose, Lambda, DynamoDB, S3 and log groups
   (`AdministratorAccess` is the simple choice for a personal account) plus
   `SignInLocalDevelopmentAccess`.
2. ```sh
   brew install awscli                       # `aws login` needs 2.32.0 or later
   aws login --profile flightly
   python3 -m venv .venv && .venv/bin/pip install boto3 "botocore[crt]"
   ```
3. `aws/deploy.sh up` (region `eu-west-3`; `WITH_FIREHOSE=false` leaves out the S3 lake,
   for example if your plan refuses Firehose).
4. Copy `aws/live_feed.txt` (address and token, gitignored) to Unity's
   `persistentDataPath`. Press L once and the Console shows the folder
   (`LiveFlights: feed ... (cloud file: ...)`).
5. Stream:
   ```sh
   AWS_PROFILE=flightly AWS_REGION=eu-west-3 .venv/bin/python scripts/stream_replay.py \
     --synthetic 600 --step 60 --duration 300 --kinesis <StreamName printed by deploy.sh>
   ```
6. Unity: tick **Live Stream** on `DataDashboard` (or start with `-stream`), Play, map view, L.
7. **After the demo: `aws/deploy.sh down`.** The stream costs money while it exists.
   `aws/deploy.sh purge` then removes the bucket.

## Check when something is missing

| Symptom | Look at |
|---|---|
| `deploy.sh up` fails | CloudFormation console → stack `flightly-live` → Events |
| Stack is in `ROLLBACK_COMPLETE` | A failed first creation cannot be updated: `aws/deploy.sh down`, then `up` again (IAM permissions can take a moment to apply) |
| Plan refuses Kinesis or Firehose | Firehose: `WITH_FIREHOSE=false`. Kinesis: it needs a paid plan; check first that your credits still apply |
| Producer finds no credentials | `eval "$(aws configure export-credentials --profile flightly --format env)"`, then run it without `AWS_PROFILE` |
| Console: `no feed ... 403` | `live_feed.txt` is old: copy it again |
| No aircraft | Is the producer running? CloudWatch logs of the consumer function |
| Nothing in `bronze/` | Firehose buffers 60 s; check `bronze-errors/` |

## Safety

- The function URL is reachable from the internet and refuses requests without the token.
  Anyone with `live_feed.txt` can read the feed and cause (small) costs.
- Use `--synthetic`. EUROCONTROL data is refused without `--allow-licensed-upload`; do not
  use that flag before EUROCONTROL has agreed.
