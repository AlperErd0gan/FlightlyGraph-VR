#!/usr/bin/env bash
# FlightlyVR live stream on AWS. Needs AWS CLI v2, signed in (aws login --profile flightly).
#   aws/deploy.sh up       create / update everything; writes aws/live_feed.txt (URL and token)
#   aws/deploy.sh down     delete the stream and functions (stops the hourly cost); keeps the bucket
#   aws/deploy.sh purge    after down: delete the bucket and everything in it
# Settings: AWS_PROFILE, AWS_REGION (eu-west-3), BUCKET, WITH_FIREHOSE (true / false).
set -euo pipefail
export AWS_PROFILE="${AWS_PROFILE:-flightly}"
export AWS_REGION="${AWS_REGION:-eu-west-3}"
STACK=flightly-live
HERE="$(cd "$(dirname "$0")" && pwd)"
ACCOUNT="$(aws sts get-caller-identity --query Account --output text)"
BUCKET="${BUCKET:-flightly-lake-$ACCOUNT-$AWS_REGION}"
FEED="$HERE/live_feed.txt"

output() {
  aws cloudformation describe-stacks --stack-name "$STACK" \
    --query "Stacks[0].Outputs[?OutputKey=='$1'].OutputValue" --output text
}

case "${1:-}" in
up)
  if ! aws s3api head-bucket --bucket "$BUCKET" 2>/dev/null; then
    aws s3api create-bucket --bucket "$BUCKET" --region "$AWS_REGION" \
      --create-bucket-configuration LocationConstraint="$AWS_REGION" >/dev/null
  fi
  aws s3api put-public-access-block --bucket "$BUCKET" --public-access-block-configuration \
    BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true
  aws s3api put-bucket-policy --bucket "$BUCKET" --policy "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Sid\":\"DenyInsecureTransport\",\"Effect\":\"Deny\",\"Principal\":\"*\",\"Action\":\"s3:*\",\"Resource\":[\"arn:aws:s3:::$BUCKET\",\"arn:aws:s3:::$BUCKET/*\"],\"Condition\":{\"Bool\":{\"aws:SecureTransport\":\"false\"}}}]}"

  # Keep the token of an earlier deployment, else make a new one. Never printed, never committed.
  TOKEN="$(sed -n 2p "$FEED" 2>/dev/null || true)"
  [ -n "$TOKEN" ] || TOKEN="$(openssl rand -hex 32)"
  OLD_URL="$(sed -n 1p "$FEED" 2>/dev/null || true)"    # kept if the deployment fails
  (umask 077; printf '%s\n%s\n' "$OLD_URL" "$TOKEN" >"$FEED")

  BUILD="$(mktemp -d)"
  trap 'rm -rf "$BUILD"' EXIT
  python3 "$HERE/render.py" "$BUILD/template.yaml"
  aws cloudformation deploy --stack-name "$STACK" --template-file "$BUILD/template.yaml" \
    --capabilities CAPABILITY_IAM --no-fail-on-empty-changeset --parameter-overrides \
    BucketName="$BUCKET" FeedToken="$TOKEN" WithFirehose="${WITH_FIREHOSE:-true}"

  (umask 077; printf '%s\n%s\n' "$(output FeedUrl)" "$TOKEN" >"$FEED")
  echo
  echo "Ready. The stream costs money until you run: aws/deploy.sh down"
  echo "1. Copy $FEED to Unity's persistentDataPath (LiveFlights logs the folder)."
  echo "2. python scripts/stream_replay.py --synthetic 600 --step 60 --kinesis $(output StreamName) --duration 300"
  echo "Bucket: $BUCKET"
  ;;
down)
  aws cloudformation delete-stack --stack-name "$STACK"
  aws cloudformation wait stack-delete-complete --stack-name "$STACK"
  echo "Deleted. Bucket $BUCKET is kept (aws/deploy.sh purge removes it)."
  ;;
purge)
  if aws cloudformation describe-stacks --stack-name "$STACK" >/dev/null 2>&1; then
    echo "Run aws/deploy.sh down first." >&2
    exit 1
  fi
  read -r -p "Delete bucket $BUCKET and all its data? Type its name: " answer
  [ "$answer" = "$BUCKET" ] || { echo "Not deleted."; exit 1; }
  aws s3 rm "s3://$BUCKET" --recursive
  aws s3api delete-bucket --bucket "$BUCKET"
  rm -f "$FEED"
  ;;
*)
  sed -n 2,6p "$0"
  exit 1
  ;;
esac
