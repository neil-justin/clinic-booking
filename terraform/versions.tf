terraform {
  required_version = "= 1.17.3"

  required_providers {
    github = {
      source  = "integrations/github"
      version = "= 6.13.0"
    }
    render = {
      source  = "render-oss/render"
      version = "= 1.9.2"
    }
  }

  # State lives in Postgres on a dedicated Neon branch; the connection string comes from PG_CONN_STR.
  backend "pg" {}
}
