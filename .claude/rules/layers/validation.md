---
paths:
  - TheCanalaveLibrary.Core/RichText/**
  - TheCanalaveLibrary.Core/Comments/**
  - TheCanalaveLibrary.Core/BlogPosts/**
  - TheCanalaveLibrary.Core/Chapters/**
  - TheCanalaveLibrary.Core/Messaging/**
  - TheCanalaveLibrary.Core/Stories/**
  - TheCanalaveLibrary.Core/Recommendations/**
---

# Validation

What a required field's validation must refuse.

## Three-Tiered Validation

- **A required rich-text field refuses blank markup.** An untouched or emptied `EditorView` hands back `<p><br></p>`, not an empty string, and `string.IsNullOrWhiteSpace` passes it: an empty comment box was posted to a public thread. Every validation of a required `EditorView` field tests it with `RichTextContent.IsBlank` (Core/RichText/): no visible text once tags are stripped and entities decoded, `&nbsp;` included. The sanitizer's allow-list carries no image or embed, so text is the only content a field can hold. (incident 2026-10-13: an emptied rich-text comment box passed `IsNullOrWhiteSpace` and was posted to a public thread)
