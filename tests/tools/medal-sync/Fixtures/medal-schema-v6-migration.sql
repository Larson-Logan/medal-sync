-- Schema-only migration for synthetic Medal 2650.738.1 databases.
-- Run after upgrading the fixture to schema 5.

DROP INDEX content_category_id;

CREATE TABLE content_tag_counts (
  tag TEXT PRIMARY KEY,
  count INTEGER NOT NULL
) WITHOUT ROWID;

CREATE TABLE content_user_tags (
  local_content_id TEXT NOT NULL,
  user_id TEXT NOT NULL,
  user_tag TEXT NOT NULL
);

CREATE INDEX content_category_recency ON contents (
  category_id, created_at,
  json_extract(metadata, '$.remoteContent.category.categoryName'), json_extract(metadata, '$.recorder.captionName')
);

CREATE INDEX content_dissociated_ids ON contents (
  json_extract(metadata, '$.dissociatedRemoteContentIds')
) WHERE json_extract(metadata, '$.dissociatedRemoteContentIds') IS NOT NULL;

CREATE INDEX content_filter_v1 ON contents (
  created_at, local_content_id, category_id, video_path, image_path,
  json_extract(metadata, '$.projectId'), json_extract(metadata, '$.isFavorited'), json_extract(metadata, '$.isImport'), json_extract(metadata, '$.recorder.sessionInProgress'), json_extract(metadata, '$.recorder.clipType'), json_extract(metadata, '$.recorder.triggerType'), json_extract(metadata, '$.remoteContent.contentType'), json_extract(metadata, '$.remoteContent.privacy'), json_extract(metadata, '$.remoteContent.subgame.id'),
  (CASE WHEN (
  remote_content_id IS NOT NULL AND (
    json_extract(metadata, '$.remoteContent.contentUrl') IS NOT NULL OR
    json_extract(metadata, '$.remoteContent.contentUrlHls') IS NOT NULL OR
    json_extract(metadata, '$.remoteContent.socialMediaVideo') IS NOT NULL OR
    json_extract(metadata, '$.remoteContent.publishedAt') IS NOT NULL OR
    json_extract(metadata, '$.remoteContent.contentUploadedAt') IS NOT NULL OR
    json_extract(metadata, '$.uploadedAt') IS NOT NULL OR
    (
  json_extract(metadata, '$.remoteContent.contentType') = 29 AND
  json_extract(metadata, '$.remoteContent.thumbnailUrl') IS NOT NULL AND
  json_extract(metadata, '$.remoteContent.thumbnailUrl') NOT LIKE '%default-content-thumbnail%'
)
  )
) THEN 1 WHEN NOT (
  remote_content_id IS NOT NULL AND (
    json_extract(metadata, '$.remoteContent.contentUrl') IS NOT NULL OR
    json_extract(metadata, '$.remoteContent.contentUrlHls') IS NOT NULL OR
    json_extract(metadata, '$.remoteContent.socialMediaVideo') IS NOT NULL OR
    json_extract(metadata, '$.remoteContent.publishedAt') IS NOT NULL OR
    json_extract(metadata, '$.remoteContent.contentUploadedAt') IS NOT NULL OR
    json_extract(metadata, '$.uploadedAt') IS NOT NULL OR
    (
  json_extract(metadata, '$.remoteContent.contentType') = 29 AND
  json_extract(metadata, '$.remoteContent.thumbnailUrl') IS NOT NULL AND
  json_extract(metadata, '$.remoteContent.thumbnailUrl') NOT LIKE '%default-content-thumbnail%'
)
  )
) THEN 0 END)
);

CREATE INDEX content_subgame_recency ON contents (
  json_extract(metadata, '$.remoteContent.subgame.id'), created_at,
  json_extract(metadata, '$.remoteContent.subgame.categoryId'), json_extract(metadata, '$.remoteContent.subgame.name'),
  json_extract(metadata, '$.remoteContent.subgame.iconUrl'), json_extract(metadata, '$.remoteContent.subgame.accessible')
) WHERE json_extract(metadata, '$.remoteContent.subgame.id') IS NOT NULL;

CREATE INDEX content_unsynced ON contents (created_at)
WHERE json_extract(metadata, '$.remoteSyncedAt') = 0;

CREATE INDEX content_user_tags_local_id ON content_user_tags (local_content_id);

CREATE TRIGGER content_counts_tags_ad AFTER DELETE ON contents
   WHEN json_extract(OLD.metadata, '$.tags') IS NOT NULL
   BEGIN
       UPDATE content_tag_counts SET count = count - (SELECT COUNT(*) FROM json_each(CASE WHEN json_type(OLD.metadata, '$.tags') = 'array' THEN json_extract(OLD.metadata, '$.tags') END) WHERE value = content_tag_counts.tag)
         WHERE tag IN (SELECT value FROM json_each(CASE WHEN json_type(OLD.metadata, '$.tags') = 'array' THEN json_extract(OLD.metadata, '$.tags') END));
       DELETE FROM content_tag_counts WHERE count <= 0 AND tag IN (SELECT value FROM json_each(CASE WHEN json_type(OLD.metadata, '$.tags') = 'array' THEN json_extract(OLD.metadata, '$.tags') END));
   END;

CREATE TRIGGER content_counts_tags_ai AFTER INSERT ON contents
   WHEN json_extract(NEW.metadata, '$.tags') IS NOT NULL
   BEGIN
       INSERT INTO content_tag_counts (tag, count)
         SELECT value, 1 FROM json_each(CASE WHEN json_type(NEW.metadata, '$.tags') = 'array' THEN json_extract(NEW.metadata, '$.tags') END) WHERE value IS NOT NULL
         ON CONFLICT(tag) DO UPDATE SET count = count + 1;
   END;

CREATE TRIGGER content_counts_tags_au AFTER UPDATE OF metadata ON contents
   WHEN json_extract(OLD.metadata, '$.tags') IS NOT json_extract(NEW.metadata, '$.tags')
   BEGIN
       UPDATE content_tag_counts SET count = count - (SELECT COUNT(*) FROM json_each(CASE WHEN json_type(OLD.metadata, '$.tags') = 'array' THEN json_extract(OLD.metadata, '$.tags') END) WHERE value = content_tag_counts.tag)
         WHERE tag IN (SELECT value FROM json_each(CASE WHEN json_type(OLD.metadata, '$.tags') = 'array' THEN json_extract(OLD.metadata, '$.tags') END));
       DELETE FROM content_tag_counts WHERE count <= 0 AND tag IN (SELECT value FROM json_each(CASE WHEN json_type(OLD.metadata, '$.tags') = 'array' THEN json_extract(OLD.metadata, '$.tags') END));
       INSERT INTO content_tag_counts (tag, count)
         SELECT value, 1 FROM json_each(CASE WHEN json_type(NEW.metadata, '$.tags') = 'array' THEN json_extract(NEW.metadata, '$.tags') END) WHERE value IS NOT NULL
         ON CONFLICT(tag) DO UPDATE SET count = count + 1;
   END;

CREATE TRIGGER content_counts_user_tags_ad AFTER DELETE ON contents
   WHEN json_extract(OLD.metadata, '$.userTags') IS NOT NULL
   BEGIN
       DELETE FROM content_user_tags WHERE local_content_id = OLD.local_content_id;
   END;

CREATE TRIGGER content_counts_user_tags_ai AFTER INSERT ON contents
   WHEN json_extract(NEW.metadata, '$.userTags') IS NOT NULL
   BEGIN
       INSERT INTO content_user_tags (local_content_id, user_id, user_tag)
         SELECT NEW.local_content_id, CASE WHEN type = 'object' THEN json_extract(value, '$.userId') END, value FROM json_each(CASE WHEN json_type(NEW.metadata, '$.userTags') = 'array' THEN json_extract(NEW.metadata, '$.userTags') END)
         WHERE CASE WHEN type = 'object' THEN json_extract(value, '$.userId') END IS NOT NULL;
   END;

CREATE TRIGGER content_counts_user_tags_au AFTER UPDATE OF metadata ON contents
   WHEN json_extract(OLD.metadata, '$.userTags') IS NOT json_extract(NEW.metadata, '$.userTags')
   BEGIN
       DELETE FROM content_user_tags WHERE local_content_id = OLD.local_content_id;
       INSERT INTO content_user_tags (local_content_id, user_id, user_tag)
         SELECT NEW.local_content_id, CASE WHEN type = 'object' THEN json_extract(value, '$.userId') END, value FROM json_each(CASE WHEN json_type(NEW.metadata, '$.userTags') = 'array' THEN json_extract(NEW.metadata, '$.userTags') END)
         WHERE CASE WHEN type = 'object' THEN json_extract(value, '$.userId') END IS NOT NULL;
   END;

UPDATE content_counts SET count = 4 WHERE key = '__defsVersion';
PRAGMA user_version = 6;
