provider "github" {
  owner = "neil-justin"
}

import {
  to = github_repository.clinic
  id = "clinic-booking"
}

resource "github_repository" "clinic" {
  name                        = "clinic-booking"
  description                 = "Appointment booking and waitlist for a single clinic: .NET API, Angular web client, Flutter Android client."
  visibility                  = "public"
  has_issues                  = true
  has_projects                = true
  has_wiki                    = true
  has_discussions             = false
  is_template                 = false
  allow_auto_merge            = false
  allow_merge_commit          = true
  allow_rebase_merge          = true
  allow_squash_merge          = true
  allow_update_branch         = false
  delete_branch_on_merge      = true
  web_commit_signoff_required = false
  topics = [
    "angular",
    "appointment-booking",
    "aspnet-core",
    "clinic-appointment",
    "dotnet",
    "flutter",
    "postgresql",
    "redis",
    "waitlist",
  ]
}

import {
  to = github_branch_protection.main
  id = "clinic-booking:main"
}

resource "github_branch_protection" "main" {
  repository_id                   = github_repository.clinic.node_id
  pattern                         = "main"
  enforce_admins                  = false
  allows_deletions                = false
  allows_force_pushes             = false
  force_push_bypassers            = []
  lock_branch                     = false
  require_signed_commits          = false
  require_conversation_resolution = false
  required_linear_history         = false

  required_status_checks {
    strict = true
    contexts = [
      "unit",
      "integration",
      "lint",
      "sast",
      "secrets",
      "dependencies",
      "supply-chain",
      "coverage",
      "zap",
    ]
  }
}

locals {
  environments = toset(["staging", "production"])
}

import {
  for_each = local.environments
  to       = github_repository_environment.environment[each.key]
  id       = "clinic-booking:${each.key}"
}

resource "github_repository_environment" "environment" {
  for_each          = local.environments
  repository        = github_repository.clinic.name
  environment       = each.key
  can_admins_bypass = true
}
