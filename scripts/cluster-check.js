// Shows where the data physically lives and how mongos routes queries.
// Run:  docker exec todoapp-mongos mongosh --quiet /scripts/cluster-check.js

const app = db.getSiblingDB("todoapp");

print("=== 1. Zones (config.tags) ===");
db.getSiblingDB("config").tags.find({ ns: "todoapp.tasks" }).sort({ min: 1 })
    .forEach(t => print(`  ${t.tag.padEnd(8)} ${EJSON.stringify(t.min)} .. ${EJSON.stringify(t.max)}`));

print("\n=== 2. Documents per shard (direct connection to each shard, bypassing mongos) ===");
for (const [name, host] of [["rsPublic", "shard-public:27017"], ["rsPrivate", "shard-private:27017"]]) {
    const counts = new Mongo(host).getDB("todoapp").tasks
        .aggregate([{ $group: { _id: "$visibility", n: { $sum: 1 } } }, { $sort: { _id: 1 } }]).toArray();
    print(`  ${name.padEnd(10)} ${counts.map(c => `${c._id}: ${c.n}`).join(", ") || "(empty)"}`);
}

print("\n=== 3. Query routing (explain) ===");
const shardsOf = plan => (plan.queryPlanner?.winningPlan?.shards ?? []).map(s => s.shardName).join(" + ");
const stageOf = plan => plan.queryPlanner?.winningPlan?.stage;

let e = app.tasks.find({ visibility: "Private", status: "Todo" }).explain();
print(`  find private tasks          -> ${stageOf(e)} on ${shardsOf(e)}   (targeted: shard key prefix in filter)`);

e = app.tasks.find({ visibility: "Public" }).explain();
print(`  find public tasks           -> ${stageOf(e)} on ${shardsOf(e)}`);

e = app.tasks.find({ status: "Todo" }).explain();
print(`  find all tasks (no key)     -> ${stageOf(e)} on ${shardsOf(e)}   (scatter-gather)`);

const statsPipeline = [{ $match: { visibility: "Public" } }, { $group: { _id: "$status", n: { $sum: 1 } } }];
e = app.tasks.explain().aggregate(statsPipeline);
print(`  dashboard (private off)     -> shards: ${Object.keys(e.shards ?? {}).join(" + ")}`);

e = app.tasks.explain().aggregate([{ $group: { _id: "$status", n: { $sum: 1 } } }]);
print(`  dashboard (private on)      -> shards: ${Object.keys(e.shards ?? {}).join(" + ")}`);

print("\n=== 4. Chunks (which shard owns which shard-key range) ===");
const uuid = db.getSiblingDB("config").collections.findOne({ _id: "todoapp.tasks" }).uuid;
db.getSiblingDB("config").chunks.find({ uuid }).sort({ min: 1 })
    .forEach(c => print(`  ${c.shard.padEnd(10)} ${EJSON.stringify(c.min)} .. ${EJSON.stringify(c.max)}`));
