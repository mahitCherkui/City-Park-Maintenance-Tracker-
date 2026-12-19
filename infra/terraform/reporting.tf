# Reporting lake for Tableau.
#
#   EC2 nightly export (parkops-ops export, services/ops)
#     -> s3://<reporting>/<table>/dt=YYYY-MM-DD/*.json.gz
#     -> Glue Data Catalog tables (partition projection: no crawlers, no MSCK REPAIR)
#     -> Athena workgroup (cost-capped)
#     -> Tableau Desktop/Cloud via the native Amazon Athena connector
#
# Analysts only get read access to curated, PII-free data; the operational SQLite DB is never exposed.

resource "aws_glue_catalog_database" "reporting" {
  name        = replace("${local.name}_reporting", "-", "_")
  description = "ParkOps curated reporting tables for Tableau"
}

locals {
  reporting_tables = {
    service_requests = {
      description = "One row per primary service request (daily snapshot)"
      columns = [
        { name = "tracking_code", type = "string" },
        { name = "category", type = "string" },
        { name = "status", type = "string" },
        { name = "source", type = "string" },
        { name = "is_open", type = "boolean" },
        { name = "is_safety_hazard", type = "boolean" },
        { name = "priority_score", type = "int" },
        { name = "report_count", type = "int" },
        { name = "latitude", type = "double" },
        { name = "longitude", type = "double" },
        { name = "park_name", type = "string" },
        { name = "district", type = "string" },
        { name = "crew_name", type = "string" },
        { name = "asset_tag", type = "string" },
        { name = "asset_kind", type = "string" },
        { name = "created_at_utc", type = "timestamp" },
        { name = "sla_due_at_utc", type = "timestamp" },
        { name = "resolved_at_utc", type = "timestamp" },
        { name = "sla_breached", type = "boolean" },
        { name = "hours_to_resolve", type = "double" },
        { name = "met_sla", type = "boolean" },
      ]
    }
    request_events = {
      description = "Lifecycle events for cycle-time and throughput analysis"
      columns = [
        { name = "tracking_code", type = "string" },
        { name = "event_type", type = "string" },
        { name = "from_status", type = "string" },
        { name = "to_status", type = "string" },
        { name = "actor_role", type = "string" },
        { name = "at_utc", type = "timestamp" },
      ]
    }
  }
}

resource "aws_glue_catalog_table" "reporting" {
  for_each      = local.reporting_tables
  name          = each.key
  database_name = aws_glue_catalog_database.reporting.name
  description   = each.value.description
  table_type    = "EXTERNAL_TABLE"

  parameters = {
    "classification"              = "json"
    "compressionType"             = "gzip"
    "projection.enabled"          = "true"
    "projection.dt.type"          = "date"
    "projection.dt.format"        = "yyyy-MM-dd"
    "projection.dt.range"         = "2026-01-01,NOW"
    "projection.dt.interval"      = "1"
    "projection.dt.interval.unit" = "DAYS"
    "storage.location.template"   = "s3://${aws_s3_bucket.reporting.id}/${each.key}/dt=$${dt}/"
  }

  partition_keys {
    name = "dt"
    type = "date"
  }

  storage_descriptor {
    location      = "s3://${aws_s3_bucket.reporting.id}/${each.key}/"
    input_format  = "org.apache.hadoop.mapred.TextInputFormat"
    output_format = "org.apache.hadoop.hive.ql.io.HiveIgnoreKeyTextOutputFormat"

    ser_de_info {
      serialization_library = "org.openx.data.jsonserde.JsonSerDe"
      parameters = {
        "ignore.malformed.json" = "true"
        "timestamp.formats"     = "yyyy-MM-dd HH:mm:ss"
      }
    }

    dynamic "columns" {
      for_each = each.value.columns
      content {
        name = columns.value.name
        type = columns.value.type
      }
    }
  }
}

resource "aws_athena_workgroup" "reporting" {
  name          = "${local.name}-reporting"
  description   = "Tableau and analyst queries against ParkOps reporting tables"
  force_destroy = true

  configuration {
    enforce_workgroup_configuration    = true
    publish_cloudwatch_metrics_enabled = true
    bytes_scanned_cutoff_per_query     = 1073741824 # 1 GiB guardrail per query

    result_configuration {
      output_location = "s3://${aws_s3_bucket.athena_results.id}/results/"
      encryption_configuration {
        encryption_option = "SSE_S3"
      }
    }
  }
}

# Handy saved queries that mirror the Tableau dashboards.
resource "aws_athena_named_query" "latest_snapshot" {
  name      = "latest-open-backlog"
  workgroup = aws_athena_workgroup.reporting.id
  database  = aws_glue_catalog_database.reporting.name
  query     = <<-SQL
    SELECT park_name, category, count(*) AS open_requests,
           sum(CASE WHEN sla_breached THEN 1 ELSE 0 END) AS breached
    FROM service_requests
    WHERE dt = current_date AND is_open
    GROUP BY 1, 2
    ORDER BY open_requests DESC
  SQL
}

resource "aws_athena_named_query" "sla_trend" {
  name      = "sla-compliance-trend"
  workgroup = aws_athena_workgroup.reporting.id
  database  = aws_glue_catalog_database.reporting.name
  query     = <<-SQL
    SELECT date_trunc('week', resolved_at_utc) AS week, category,
           avg(CASE WHEN met_sla THEN 1.0 ELSE 0.0 END) * 100 AS sla_compliance_pct,
           approx_percentile(hours_to_resolve, 0.5) AS median_hours
    FROM service_requests
    WHERE dt = current_date AND resolved_at_utc IS NOT NULL
    GROUP BY 1, 2
    ORDER BY 1, 2
  SQL
}

# Read-only access for Tableau. Add the Tableau service user (or federated role) to this group.
data "aws_iam_policy_document" "tableau_reader" {
  statement {
    sid = "AthenaQuery"
    actions = [
      "athena:GetWorkGroup", "athena:StartQueryExecution", "athena:StopQueryExecution",
      "athena:GetQueryExecution", "athena:GetQueryResults", "athena:GetQueryResultsStream",
      "athena:ListQueryExecutions", "athena:GetDataCatalog", "athena:ListDatabases",
      "athena:ListTableMetadata", "athena:GetTableMetadata",
    ]
    resources = [
      aws_athena_workgroup.reporting.arn,
      "arn:aws:athena:${var.region}:${local.account_id}:datacatalog/AwsDataCatalog",
    ]
  }

  statement {
    sid     = "GlueCatalogRead"
    actions = ["glue:GetDatabase", "glue:GetDatabases", "glue:GetTable", "glue:GetTables", "glue:GetPartition", "glue:GetPartitions"]
    resources = [
      "arn:aws:glue:${var.region}:${local.account_id}:catalog",
      aws_glue_catalog_database.reporting.arn,
      "arn:aws:glue:${var.region}:${local.account_id}:table/${aws_glue_catalog_database.reporting.name}/*",
    ]
  }

  statement {
    sid       = "ReadCuratedData"
    actions   = ["s3:GetObject", "s3:ListBucket", "s3:GetBucketLocation"]
    resources = [aws_s3_bucket.reporting.arn, "${aws_s3_bucket.reporting.arn}/*"]
  }

  statement {
    sid       = "QueryResults"
    actions   = ["s3:GetObject", "s3:PutObject", "s3:ListBucket", "s3:GetBucketLocation", "s3:AbortMultipartUpload"]
    resources = [aws_s3_bucket.athena_results.arn, "${aws_s3_bucket.athena_results.arn}/*"]
  }
}

resource "aws_iam_policy" "tableau_reader" {
  name        = "${local.name}-tableau-reader"
  description = "Read-only Athena/Glue/S3 access to ParkOps reporting tables for Tableau"
  policy      = data.aws_iam_policy_document.tableau_reader.json
}

resource "aws_iam_group" "tableau_readers" {
  name = "${local.name}-tableau-readers"
}

resource "aws_iam_group_policy_attachment" "tableau_readers" {
  group      = aws_iam_group.tableau_readers.name
  policy_arn = aws_iam_policy.tableau_reader.arn
}
