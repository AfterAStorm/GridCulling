# GridCulling #

A mod that serves as a replacement for other block culling mods.

Do keep in mind, it's not battle tested, and there are surely block combinations that might cause visibly hidden blocks.

Notes:
* It's client-side only.
* It calculates culling using a parallel thread (although it's probably redundant), and *may* lead to a crash depending on how the render system interacts with threads.
* It determines when to cull based on airtightness, so its a little more true to a blocks true shape.
* There's empty lists awaiting to be populated for the aforementioned troublesome block combinations.
* It works under the assumption that changing a block's visibility affects performance.
* Armor blocks cannot be culled since most don't have a FatBlock, and also are already transformed into a mesh.

## AI Assistance ##

The grid fill algorithm used was suggested by means of our AI overlords. Implementation is mostly *its* doing, except for a few bug fixes, and the session component.

For this (and any other projects); AI must be only used as a tool, and not as a replacement. If you cannot understand why or how *its* output works, then you are doing using wrong.
