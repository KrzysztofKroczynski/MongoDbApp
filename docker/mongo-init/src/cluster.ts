// Typed access to the MongoDB sharding admin commands and the cluster metadata ("config" database)
// used by the setup script. Only the fields the script actually reads are declared.

import { MaxKey, MinKey, type Db, type Document, type MongoClient } from "mongodb";

// ---- Domain types -----------------------------------------------------------------------------------

/** Zone labels attached to shards. */
export type ZoneName = "PUBLIC" | "PRIVATE";

/** Values of the "visibility" field. Must match the C# enum TaskVisibility (stored as its name). */
export type Visibility = "Public" | "Private";

/** "database.collection" */
export type Namespace = `${string}.${string}`;

/** The shard key pattern of todoapp.tasks. */
export const SHARD_KEY = { visibility: 1, _id: 1 } as const;
export type ShardKeyPattern = typeof SHARD_KEY;

/** A point in shard-key space, used as a zone range boundary. */
export interface ShardKeyBound {
    visibility: Visibility | MinKey | MaxKey;
    _id: MinKey | MaxKey;
}

export interface ZoneRange {
    zone: ZoneName;
    min: ShardKeyBound; // inclusive
    max: ShardKeyBound; // exclusive
}

export interface ShardSpec {
    /** Replica set name, also used as the shard name. */
    id: string;
    /** host:port of a replica set member, as seen from mongos. */
    host: string;
    zone: ZoneName;
}

// ---- Command responses ------------------------------------------------------------------------------

interface CommandOk {
    ok: 1;
}

interface ListShardsResponse extends CommandOk {
    shards: Array<{ _id: string; host: string; tags?: string[] }>;
}

// ---- "config" database documents --------------------------------------------------------------------

/** config.databases */
interface ConfigDatabase {
    _id: string;
    primary: string;
}

/** config.collections — one entry per sharded (or tracked) collection. */
interface ConfigCollection {
    _id: Namespace;
    key: Document;
    /** true for collections MongoDB tracks but that are NOT sharded. */
    unsplittable?: boolean;
}

/** config.tags — one entry per zone range. */
export interface ConfigTag {
    ns: Namespace;
    min: ShardKeyBound;
    max: ShardKeyBound;
    tag: ZoneName;
}

// ---- Cluster admin wrapper --------------------------------------------------------------------------

/** The sharding admin commands the setup needs, each with typed arguments and result. Talks to mongos. */
export class ClusterAdmin {
    private readonly admin: Db;
    private readonly config: Db;

    constructor(client: MongoClient) {
        this.admin = client.db("admin");
        this.config = client.db("config");
    }

    /** The single place where an untyped command result is given its declared type. */
    private async run<TResponse extends CommandOk>(command: Document): Promise<TResponse> {
        return (await this.admin.command(command)) as TResponse;
    }

    async shardIds(): Promise<string[]> {
        const response = await this.run<ListShardsResponse>({ listShards: 1 });
        return response.shards.map(s => s._id);
    }

    async addShard(shard: ShardSpec): Promise<void> {
        await this.run({ addShard: `${shard.id}/${shard.host}`, name: shard.id });
    }

    /** Idempotent: adding a zone a shard already has is a no-op. */
    async addShardToZone(shard: ShardSpec): Promise<void> {
        await this.run({ addShardToZone: shard.id, zone: shard.zone });
    }

    async databaseExists(name: string): Promise<boolean> {
        return (await this.config.collection<ConfigDatabase>("databases").countDocuments({ _id: name })) > 0;
    }

    async createDatabase(name: string, primaryShard: string): Promise<void> {
        await this.run({ enableSharding: name, primaryShard });
    }

    async zoneRanges(ns: Namespace): Promise<ConfigTag[]> {
        return this.config.collection<ConfigTag>("tags").find({ ns }).sort({ min: 1 }).toArray();
    }

    async addZoneRange(ns: Namespace, range: ZoneRange): Promise<void> {
        await this.run({ updateZoneKeyRange: ns, min: range.min, max: range.max, zone: range.zone });
    }

    async isSharded(ns: Namespace): Promise<boolean> {
        const entry = await this.config
            .collection<ConfigCollection>("collections")
            .findOne({ _id: ns, unsplittable: { $ne: true } });
        return entry !== null;
    }

    async shardCollection(ns: Namespace, key: ShardKeyPattern): Promise<void> {
        await this.run({ shardCollection: ns, key });
    }
}

// MinKey / MaxKey: the lowest / highest possible value of any BSON type. Exported as ready-made instances.
export const LOWEST = new MinKey();
export const HIGHEST = new MaxKey();
