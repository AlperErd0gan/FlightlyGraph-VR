#!/usr/bin/env bash
# FlightlyVR on-demand replay on AWS. Needs AWS CLI v2 (aws login --profile flightly) and uv.
#   aws/deploy.sh up       create / update the bucket, both functions; writes aws/live_feed.txt (no data is sent)
#   aws/deploy.sh upload --allow-licensed-upload   send the 4 input files (EUROCONTROL data) to the bucket
#   aws/deploy.sh build [YYYY-MM-DD]   make the flights file of MONTH in the cloud (default: its busiest day);
#                       the feed plays the last one built, or ?day=YYYY-MM-DD
#   aws/deploy.sh down     delete the functions and the public address; the bucket AND ITS DATA stay
#   aws/deploy.sh purge    after down: delete the bucket and everything in it
# Settings: AWS_PROFILE, AWS_REGION (default: the profile's), BUCKET, MONTH (2021-02),
#           SPEED (1 = real time), RAW_DIR (new_data).
set -euo pipefail
export AWS_PROFILE="${AWS_PROFILE:-flightly}"
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(dirname "$HERE")"
STACK=flightly-live
MONTH="${MONTH:-2021-02}"
RAW_DIR="${RAW_DIR:-$ROOT/new_data}"
FEED="$HERE/live_feed.txt"

case "${1:-}" in
up | upload | build | down | purge) ;;
*)
  sed -n 2,9p "$0"
  exit 1
  ;;
esac
if [ "$1" = upload ] && [ "${2:-}" != --allow-licensed-upload ]; then
  echo "The inputs are EUROCONTROL data (research licence). Only if EUROCONTROL allows it:" >&2
  echo "  aws/deploy.sh upload --allow-licensed-upload" >&2
  exit 1
fi

AWS_REGION="${AWS_REGION:-$(aws configure get region || true)}"
if [ -z "$AWS_REGION" ]; then
  echo "No region. Run again with AWS_REGION=<your project's region> (the AWS console shows it)." >&2
  exit 1
fi
export AWS_REGION
ACCOUNT="$(aws sts get-caller-identity --query Account --output text)"
BUCKET="${BUCKET:-flightly-lake-$ACCOUNT-$AWS_REGION}"

output() {
  aws cloudformation describe-stacks --stack-name "$STACK" \
    --query "Stacks[0].Outputs[?OutputKey=='$1'].OutputValue" --output text
}

case "$1" in
up)
  WORK="$(mktemp -d)"
  trap 'rm -rf "$WORK"' EXIT
  echo "Packaging the code ..."
  python3 "$HERE/package.py" "$WORK" >"$WORK/names"
  BUILD_ZIP="$(sed -n 1p "$WORK/names")"
  FEED_ZIP="$(sed -n 2p "$WORK/names")"

  if ! aws s3api head-bucket --bucket "$BUCKET" 2>/dev/null; then
    aws s3api create-bucket --bucket "$BUCKET" --region "$AWS_REGION" \
      --create-bucket-configuration LocationConstraint="$AWS_REGION" >/dev/null
  fi
  aws s3api put-public-access-block --bucket "$BUCKET" --public-access-block-configuration \
    BlockPublicAcls=true,IgnorePublicAcls=true,BlockPublicPolicy=true,RestrictPublicBuckets=true
  aws s3api put-bucket-policy --bucket "$BUCKET" --policy "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Sid\":\"DenyInsecureTransport\",\"Effect\":\"Deny\",\"Principal\":\"*\",\"Action\":\"s3:*\",\"Resource\":[\"arn:aws:s3:::$BUCKET\",\"arn:aws:s3:::$BUCKET/*\"],\"Condition\":{\"Bool\":{\"aws:SecureTransport\":\"false\"}}}]}"
  aws s3 cp "$WORK/$BUILD_ZIP" "s3://$BUCKET/code/$BUILD_ZIP" --only-show-errors
  aws s3 cp "$WORK/$FEED_ZIP" "s3://$BUCKET/code/$FEED_ZIP" --only-show-errors

  # Keep the token of an earlier deployment, else make a new one. Never printed, never committed.
  TOKEN="$(sed -n 2p "$FEED" 2>/dev/null || true)"
  [ -n "$TOKEN" ] || TOKEN="$(openssl rand -hex 32)"
  OLD_URL="$(sed -n 1p "$FEED" 2>/dev/null || true)"    # kept if the deployment fails
  (umask 077; printf '%s\n%s\n' "$OLD_URL" "$TOKEN" >"$FEED")

  aws cloudformation deploy --stack-name "$STACK" --template-file "$HERE/template.yaml" \
    --capabilities CAPABILITY_IAM --no-fail-on-empty-changeset --parameter-overrides \
    BucketName="$BUCKET" FeedToken="$TOKEN" BuildCode="code/$BUILD_ZIP" FeedCode="code/$FEED_ZIP" \
    Month="$MONTH" Speed="${SPEED:-1}"

  (umask 077; printf '%s\n%s\n' "$(output FeedAddress)" "$TOKEN" >"$FEED")
  echo
  echo "Ready (no data sent yet). Next:"
  echo "1. aws/deploy.sh upload --allow-licensed-upload"
  echo "2. aws/deploy.sh build"
  echo "3. Copy aws/live_feed.txt privately to Unity's persistentDataPath."
  echo "Remove everything afterwards: aws/deploy.sh down, then aws/deploy.sh purge"
  ;;
upload)
  SPAN="$(python3 -c 'import sys; sys.path.insert(0, sys.argv[1]); import lambda_build as b; n = b.raw_names(sys.argv[2]); print(n["--flights"]); print(n["--points"])' "$HERE" "$MONTH")"
  FILES=()
  # Found in RAW_DIR or one folder below it (flights.zip unpacks to flights/<year>/). The points file is
  # optional: without it the month is built with great-circle paths (real times, approximate route).
  while read -r name; do
    found="$(find "$RAW_DIR" -maxdepth 2 -name "$name" -print -quit)"
    if [ -n "$found" ]; then FILES+=("$found")
    elif [[ "$name" == Flight_Points_Actual_* ]]; then echo "No $name: great-circle paths will be used."
    else echo "Missing: $name" >&2; exit 1; fi
  done <<<"$SPAN"
  FILES+=("$ROOT/data/processed/nodes_ectrl.json" "$ROOT/data/processed/edges_ectrl.json")
  for file in "${FILES[@]}"; do
    [ -f "$file" ] || { echo "Missing: $file" >&2; exit 1; }
  done
  for file in "${FILES[@]}"; do
    aws s3 cp "$file" "s3://$BUCKET/raw/$(basename "$file")" --only-show-errors
    echo "sent $(basename "$file")"
  done
  ;;
build)
  NAME="$(output BuildFunction)"
  REPLY="$(mktemp)"
  trap 'rm -f "$REPLY"' EXIT
  echo "Building in the cloud (waits for the result) ..."
  # One attempt and a long wait: a retry would start a second build.
  ERROR="$(AWS_MAX_ATTEMPTS=1 aws lambda invoke --function-name "$NAME" --cli-read-timeout 660 \
    --cli-binary-format raw-in-base64-out --payload "{\"month\":\"$MONTH\",\"day\":\"${2:-busiest}\",\"latest\":true}" \
    --query FunctionError --output text "$REPLY")"
  cat "$REPLY"
  echo
  if [ "$ERROR" != None ]; then
    echo "Build failed: see the CloudWatch log of $NAME." >&2
    exit 1
  fi
  ;;
down)
  aws cloudformation delete-stack --stack-name "$STACK"
  aws cloudformation wait stack-delete-complete --stack-name "$STACK"
  echo "Deleted the functions and the public address."
  echo "The bucket and its EUROCONTROL data are still there: aws/deploy.sh purge removes them."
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
esac
