---
paths:
  - TheCanalaveLibrary.Core/BlogPosts/**
  - TheCanalaveLibrary.Server/BlogPosts/**
  - TheCanalaveLibrary.Server/Data/Configurations/**
  - TheCanalaveLibrary.SharedUI/BlogPosts/**
---

# Blog posts and polls

What an embedded poll is, why it outlives its owner, and what a group post may speak about.

## Group blog posts are not story-linkable

- Group posts are for topics about what the group is about; only *profile* posts speak about a specific story. Restores the original TPT design (the shipped `StoryId` was a deviation). (chosen 2026-07-25)

## Poll-owner delete behavior

- An embedded poll is part of the post it lives in, so it inherits the post's classification: content, which survives anonymized. Poll-death-with-owner is declined as an exception — it would destroy *other* users' votes as collateral, which no reading of `the author left` justifies. (chosen 2026-08-06)
