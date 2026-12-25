provider "render" {}

variable "render_production_service_id" {
  type = string
}

variable "render_staging_service_id" {
  type = string
}

locals {
  render_services = {
    production = {
      name = "clinic-booking-api"
      id   = var.render_production_service_id
    }
    staging = {
      name = "clinic-booking-api-staging"
      id   = var.render_staging_service_id
    }
  }
}

import {
  for_each = local.render_services
  to       = render_web_service.api[each.key]
  id       = each.value.id
}

resource "render_web_service" "api" {
  for_each = local.render_services

  name              = each.value.name
  plan              = "free"
  region            = "singapore"
  health_check_path = "/health/ready"

  runtime_source = {
    image = {
      image_url = "ghcr.io/neil-justin/clinic-booking"
      tag       = "latest"
    }
  }

  # CI deploys commit tags; secrets stay in the Render dashboard.
  lifecycle {
    ignore_changes = [env_vars, runtime_source]
  }
}
