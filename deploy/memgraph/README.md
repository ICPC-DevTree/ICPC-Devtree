# Memgraph: roadmap graph

The API stores three kinds of nodes and three relationships (see `MemgraphTopicGraph.cs`):

```
(:Topic)-[:PREREQUISITE_OF]->(:Topic)   (:Problem)-[:IN_TOPIC]->(:Topic)   (:Student)-[:SOLVED]->(:Problem)
```

Topics and prerequisites are created by the API itself on first use (idempotent `MERGE`), so there is nothing to load by hand.

## Rules

- The service is only on the internal Docker network (`backend`). Never publish port 7687, 7444 or 3000.
- Authentication is mandatory. The container creates the account `MEMGRAPH_APP_USER` / `MEMGRAPH_APP_PASSWORD` at startup (both must be set, otherwise Memgraph would accept anyone) and the API refuses to connect without them.
- The image tag is pinned (`MEMGRAPH_IMAGE`, default `memgraph/memgraph:3.15.0`). If the existing `memgraph-data` volume was written by a newer build, set `MEMGRAPH_IMAGE` to that exact version: Memgraph cannot open data from a newer version.
- Without `MEMGRAPH_URI`, or when Memgraph is down, the roadmap falls back to an in-memory calculation and the UI says so.
- License values (`MEMGRAPH_ORGANIZATION_NAME`, `MEMGRAPH_ENTERPRISE_LICENSE`) live in `deploy/.env` on the server only.

## Least-privilege user (Enterprise edition, optional)

The account created from `.env` is the first user, so it is a superuser and the API uses it by default. To give the API less, create a second user below and point only the `api` service at it (`Memgraph__User` / `Memgraph__Password` in a compose override). Run once on the server, with the password taken from your shell, not typed into a file:

```bash
docker compose exec memgraph mgconsole --username "$MEMGRAPH_APP_USER" --password "$MEMGRAPH_APP_PASSWORD" <<EOF
CREATE USER devtree_api IDENTIFIED BY '$NEW_PASSWORD';
GRANT MATCH, CREATE, MERGE, SET, DELETE, INDEX TO devtree_api;
EOF
```

Then restart the `api` service. Check the privilege names against the Memgraph documentation for the version you run (`SHOW PRIVILEGES FOR devtree_api;`).
