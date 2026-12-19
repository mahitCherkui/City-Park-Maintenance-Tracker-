output "public_ip" {
  description = "Elastic IP of the application host. Point DNS here."
  value       = aws_eip.app.public_ip
}

output "instance_id" {
  description = "Set as the GitHub Actions variable EC2_INSTANCE_ID."
  value       = aws_instance.app.id
}

output "ecr_registry" {
  description = "Set as the GitHub Actions variable ECR_REGISTRY."
  value       = "${local.account_id}.dkr.ecr.${var.region}.amazonaws.com"
}

output "github_deploy_role_arn" {
  description = "Set as the GitHub Actions variable AWS_DEPLOY_ROLE_ARN."
  value       = aws_iam_role.github_deploy.arn
}

output "backup_bucket" {
  value = aws_s3_bucket.backups.id
}

output "reporting_bucket" {
  value = aws_s3_bucket.reporting.id
}

output "athena_workgroup" {
  description = "Use in the Tableau Amazon Athena connection."
  value       = aws_athena_workgroup.reporting.name
}

output "athena_results_location" {
  description = "S3 staging directory for the Tableau Athena connection."
  value       = "s3://${aws_s3_bucket.athena_results.id}/results/"
}

output "glue_database" {
  value = aws_glue_catalog_database.reporting.name
}

output "tableau_readers_group" {
  description = "Add the Tableau service identity to this IAM group."
  value       = aws_iam_group.tableau_readers.name
}

output "ops_dashboard_url" {
  value = "https://${var.region}.console.aws.amazon.com/cloudwatch/home?region=${var.region}#dashboards:name=${aws_cloudwatch_dashboard.ops.dashboard_name}"
}

output "ses_dkim_records" {
  description = "CNAME records to publish so SES can send resident email from your domain."
  value = var.notification_email_from == "" ? [] : [
    for t in aws_sesv2_email_identity.notifications[0].dkim_signing_attributes[0].tokens :
    "${t}._domainkey.${local.email_domain} CNAME ${t}.dkim.amazonses.com"
  ]
}
