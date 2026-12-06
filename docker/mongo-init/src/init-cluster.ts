// =====================================================================================================
//  Cluster setup — run by the `mongo-init` container on every `docker compose up`, before the app starts.
//
//  Result: one collection, todoapp.tasks, split over two shards:
//      tasks with visibility "Private"  →  shard-private
//      all other tasks                  →  shard-public
//
//  Safe to run again: every step checks first whether it was already done.
//  If anything fails, Node exits with an error code and docker compose does not start the app.
// =====================================================================================================

import { BSON, MongoClient } from "mongodb";
import { ClusterAdmin, HIGHEST, LOWEST, SHARD_KEY, type Namespace, type ShardSpec } from "./cluster.js";

const PUBLIC_SHARD: ShardSpec = { id: "rsPublic", host: "shard-public:27017", zone: "PUBLIC" };
const PRIVATE_SHARD: ShardSpec = { id: "rsPrivate", host: "shard-private:27017", zone: "PRIVATE" };
const TASKS: Namespace = "todoapp.tasks";

// Connect to the router (mongos). All commands below go through it.
const client = new MongoClient(process.env["MONGOS_URI"] ?? "mongodb://localhost:27018");
await client.connect();
const cluster = new ClusterAdmin(client);


// ---- Step 1: register the public and the private shard with the router ------------------------------
const registeredShards = await cluster.shardIds();

if (!registeredShards.includes(PUBLIC_SHARD.id)) {
    await cluster.addShard(PUBLIC_SHARD);
    console.log("added public shard");
}
if (!registeredShards.includes(PRIVATE_SHARD.id)) {
    await cluster.addShard(PRIVATE_SHARD);
    console.log("added private shard");
}


// ---- Step 2: label the shards: public shard = zone PUBLIC, private shard = zone PRIVATE -------------
await cluster.addShardToZone(PUBLIC_SHARD);   // does nothing if the label is already there
await cluster.addShardToZone(PRIVATE_SHARD);


// ---- Step 3: create the database "todoapp", with the public shard as its home -----------------------
if (!(await cluster.databaseExists("todoapp"))) {
    await cluster.createDatabase("todoapp", PUBLIC_SHARD.id);
    console.log("created database todoapp");
}


// ---- Step 4: decide which tasks belong to which zone ------------------------------------------------
// The shard key is { visibility, _id }. MongoDB orders all tasks by it — first by visibility
// ("Private" sorts before "Public"), then by _id:
//
//     lowest ......... "Private" ......... "Public" ......... highest
//     |---- PUBLIC ----|----- PRIVATE -----|------ PUBLIC ------|
//
// So: visibility "Private" → zone PRIVATE → private shard. Everything else → zone PUBLIC → public shard.
// PUBLIC needs two ranges because it sits on both sides of PRIVATE. The first one is normally empty (the app only
// writes "Public"/"Private"); without it that part has no zone and MongoDB may put it on the private shard.
const startOfPrivate = { visibility: "Private", _id: LOWEST } as const;
const startOfPublic = { visibility: "Public", _id: LOWEST } as const;

const zonesAlreadyDefined = (await cluster.zoneRanges(TASKS)).length > 0;
if (!zonesAlreadyDefined) {
    await cluster.addZoneRange(TASKS, { zone: "PUBLIC", min: { visibility: LOWEST, _id: LOWEST }, max: startOfPrivate });
    await cluster.addZoneRange(TASKS, { zone: "PRIVATE", min: startOfPrivate, max: startOfPublic });
    await cluster.addZoneRange(TASKS, { zone: "PUBLIC", min: startOfPublic, max: { visibility: HIGHEST, _id: HIGHEST } });
    console.log("defined zones: Private → private shard, everything else → public shard");
}


// ---- Step 5: create the tasks collection, sharded on { visibility, _id } ----------------------------
// The zones from step 4 already exist, so the empty collection starts out split correctly:
// the "Private" range on the private shard, the rest on the public shard.
if (!(await cluster.isSharded(TASKS))) {
    await cluster.shardCollection(TASKS, SHARD_KEY);
    console.log("created sharded collection todoapp.tasks");
}


// ---- Done: show the result and disconnect -----------------------------------------------------------
console.log("cluster ready. zones of todoapp.tasks:");
for (const range of await cluster.zoneRanges(TASKS)) {
    console.log(`  ${range.tag.padEnd(8)} from ${BSON.EJSON.stringify(range.min)} to ${BSON.EJSON.stringify(range.max)}`);
}

await client.close();
