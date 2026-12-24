/**
 * Pure client-side 3MF Core Specification (v1.2.3) multi-material exporter.
 * Produces a valid ZIP archive containing [Content_Types].xml, _rels/.rels, and 3D/3dmodel.model
 * with <basematerials> color definitions and multi-part <components> assemblies for Bambu Studio / AMS.
 */

const CONTENT_TYPES_XML = `<?xml version="1.0" encoding="UTF-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" />
  <Default Extension="model" ContentType="application/vnd.ms-package.3dmanufacturing-3dmodel+xml" />
</Types>`;

const RELS_XML = `<?xml version="1.0" encoding="UTF-8"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
  <Relationship Target="/3D/3dmodel.model" Id="rel0" Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel" />
</Relationships>`;

// Precompute standard IEEE 802.3 CRC-32 lookup table
const CRC32_TABLE = (() => {
    const table = new Uint32Array(256);
    for (let i = 0; i < 256; i++) {
        let c = i;
        for (let k = 0; k < 8; k++) {
            c = (c & 1) ? (0xEDB88320 ^ (c >>> 1)) : (c >>> 1);
        }
        table[i] = c >>> 0;
    }
    return table;
})();

function crc32(bytes) {
    let crc = 0xFFFFFFFF;
    for (let i = 0; i < bytes.length; i++) {
        crc = CRC32_TABLE[(crc ^ bytes[i]) & 0xFF] ^ (crc >>> 8);
    }
    return (crc ^ 0xFFFFFFFF) >>> 0;
}

function normalizeDisplayColor(hex, fallback) {
    const clean = (hex || fallback).trim().replace(/^#/, '');
    if (/^[0-9a-fA-F]{6}$/.test(clean)) {
        return `#${clean.toUpperCase()}FF`;
    }
    if (/^[0-9a-fA-F]{8}$/.test(clean)) {
        return `#${clean.toUpperCase()}`;
    }
    return fallback;
}

function escapeXml(text) {
    return String(text ?? '')
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;');
}

function fmtCoord(n) {
    const rounded = Math.round(n * 10000) / 10000;
    return Object.is(rounded, -0) ? '0' : String(rounded);
}

/**
 * Serializes a Three.js BufferGeometry into welded <mesh> XML (Z-up millimeters).
 * Optional transformFn(x, y, z) -> [nx, ny, nz] applies per-part offsets/rotations directly into vertices.
 */
function serializeMeshXml(geometry, transformFn = null) {
    const pos = geometry?.attributes?.position;
    if (!pos || pos.count < 3) {
        return null;
    }

    const indexAttr = geometry.index;
    const triCount = indexAttr ? Math.floor(indexAttr.count / 3) : Math.floor(pos.count / 3);
    if (triCount === 0) {
        return null;
    }

    const vertexMap = new Map();
    const vertexLines = [];
    const triLines = [];

    const getVertexIndex = (rawIndex) => {
        let x = pos.getX(rawIndex);
        let y = pos.getY(rawIndex);
        let z = pos.getZ(rawIndex);
        if (transformFn) {
            [x, y, z] = transformFn(x, y, z);
        }
        const sx = fmtCoord(x);
        const sy = fmtCoord(y);
        const sz = fmtCoord(z);
        const key = `${sx},${sy},${sz}`;
        let mapped = vertexMap.get(key);
        if (mapped === undefined) {
            mapped = vertexLines.length;
            vertexMap.set(key, mapped);
            vertexLines.push(`          <vertex x="${sx}" y="${sy}" z="${sz}" />`);
        }
        return mapped;
    };

    for (let t = 0; t < triCount; t++) {
        const i0 = indexAttr ? indexAttr.getX(t * 3) : t * 3;
        const i1 = indexAttr ? indexAttr.getX(t * 3 + 1) : t * 3 + 1;
        const i2 = indexAttr ? indexAttr.getX(t * 3 + 2) : t * 3 + 2;

        const v1 = getVertexIndex(i0);
        const v2 = getVertexIndex(i1);
        const v3 = getVertexIndex(i2);
        if (v1 === v2 || v2 === v3 || v1 === v3) {
            continue;
        }
        triLines.push(`          <triangle v1="${v1}" v2="${v2}" v3="${v3}" />`);
    }

    if (triLines.length === 0) {
        return null;
    }

    return `      <mesh>\n        <vertices>\n${vertexLines.join('\n')}\n        </vertices>\n        <triangles>\n${triLines.join('\n')}\n        </triangles>\n      </mesh>`;
}

/**
 * Builds an uncompressed (STORE) ZIP archive Uint8Array from [{ name, data: Uint8Array }].
 */
export function buildZipArchive(entries) {
    const encoder = new TextEncoder();
    const localParts = [];
    const centralParts = [];
    let offset = 0;

    for (const entry of entries) {
        const nameBytes = encoder.encode(entry.name);
        const dataBytes = entry.data instanceof Uint8Array ? entry.data : encoder.encode(entry.data);
        const crc = crc32(dataBytes);
        const size = dataBytes.length;

        // Local file header (30 bytes + name)
        const localHeader = new Uint8Array(30 + nameBytes.length);
        const lv = new DataView(localHeader.buffer);
        lv.setUint32(0, 0x04034b50, true); // Local file header signature
        lv.setUint16(4, 20, true);         // Version needed (2.0)
        lv.setUint16(6, 0x0800, true);     // UTF-8 filename flag
        lv.setUint16(8, 0, true);          // Compression method: 0 = STORE
        lv.setUint16(10, 0, true);         // Mod time
        lv.setUint16(12, 0, true);         // Mod date
        lv.setUint32(14, crc, true);       // CRC-32
        lv.setUint32(18, size, true);      // Compressed size
        lv.setUint32(22, size, true);      // Uncompressed size
        lv.setUint16(26, nameBytes.length, true);
        lv.setUint16(28, 0, true);         // Extra field length
        localHeader.set(nameBytes, 30);

        localParts.push(localHeader, dataBytes);

        // Central directory header (46 bytes + name)
        const centralHeader = new Uint8Array(46 + nameBytes.length);
        const cv = new DataView(centralHeader.buffer);
        cv.setUint32(0, 0x02014b50, true); // Central directory signature
        cv.setUint16(4, 20, true);         // Version made by
        cv.setUint16(6, 20, true);         // Version needed
        cv.setUint16(8, 0x0800, true);     // UTF-8 flag
        cv.setUint16(10, 0, true);         // Method: STORE
        cv.setUint16(12, 0, true);
        cv.setUint16(14, 0, true);
        cv.setUint32(16, crc, true);
        cv.setUint32(20, size, true);
        cv.setUint32(24, size, true);
        cv.setUint16(28, nameBytes.length, true);
        cv.setUint16(30, 0, true);
        cv.setUint16(32, 0, true);
        cv.setUint16(34, 0, true);
        cv.setUint16(36, 0, true);
        cv.setUint32(38, 0, true);
        cv.setUint32(42, offset, true);    // Relative offset of local header
        centralHeader.set(nameBytes, 46);

        centralParts.push(centralHeader);
        offset += localHeader.length + dataBytes.length;
    }

    const centralSize = centralParts.reduce((sum, part) => sum + part.length, 0);
    const eocd = new Uint8Array(22);
    const ev = new DataView(eocd.buffer);
    ev.setUint32(0, 0x06054b50, true);     // End of central directory signature
    ev.setUint16(4, 0, true);
    ev.setUint16(6, 0, true);
    ev.setUint16(8, entries.length, true);
    ev.setUint16(10, entries.length, true);
    ev.setUint32(12, centralSize, true);
    ev.setUint32(16, offset, true);
    ev.setUint16(20, 0, true);

    const totalLen = offset + centralSize + eocd.length;
    const output = new Uint8Array(totalLen);
    let cursor = 0;
    for (const part of localParts) {
        output.set(part, cursor);
        cursor += part.length;
    }
    for (const part of centralParts) {
        output.set(part, cursor);
        cursor += part.length;
    }
    output.set(eocd, cursor);
    return output;
}

/**
 * Generates a multi-color 3MF Blob.
 *
 * @param {object} options
 * @param {string} options.baseColorHex - Hex color for material index 0 (Base Filament)
 * @param {string} options.accentColorHex - Hex color for material index 1 (Detail Filament)
 * @param {Array<{
 *   name: string,
 *   offset?: [number, number, number],
 *   parts: Array<{ name: string, geometry: object, materialIndex: number, transformFn?: Function }>
 * }>} options.assemblies
 */
export function buildMultiColor3MfBytes({ baseColorHex, accentColorHex, assemblies }) {
    const baseColor = normalizeDisplayColor(baseColorHex, '#1D70D6FF');
    const accentColor = normalizeDisplayColor(accentColorHex, '#FACC15FF');

    const objectBlocks = [];
    const buildItems = [];
    let nextId = 2; // id="1" is reserved for <basematerials>

    for (const assembly of assemblies) {
        const componentIds = [];

        for (const part of assembly.parts) {
            const meshXml = serializeMeshXml(part.geometry, part.transformFn ?? null);
            if (!meshXml) continue;

            const partId = nextId++;
            const pindex = part.materialIndex === 1 ? 1 : 0;
            objectBlocks.push(
                `    <object id="${partId}" name="${escapeXml(part.name)}" type="model" pid="1" pindex="${pindex}">\n${meshXml}\n    </object>`
            );
            componentIds.push(partId);
        }

        if (componentIds.length === 0) continue;

        const [tx, ty, tz] = assembly.offset ?? [0, 0, 0];
        const transformAttr = (tx !== 0 || ty !== 0 || tz !== 0)
            ? ` transform="1 0 0 0 1 0 0 0 1 ${fmtCoord(tx)} ${fmtCoord(ty)} ${fmtCoord(tz)}"`
            : '';

        if (componentIds.length === 1) {
            buildItems.push(`    <item objectid="${componentIds[0]}"${transformAttr} />`);
        } else {
            const assemblyId = nextId++;
            const comps = componentIds.map((id) => `        <component objectid="${id}" />`).join('\n');
            objectBlocks.push(
                `    <object id="${assemblyId}" name="${escapeXml(assembly.name)}" type="model">\n      <components>\n${comps}\n      </components>\n    </object>`
            );
            buildItems.push(`    <item objectid="${assemblyId}"${transformAttr} />`);
        }
    }

    if (buildItems.length === 0) {
        throw new Error('No 3D geometry available for 3MF export.');
    }

    const modelXml = `<?xml version="1.0" encoding="UTF-8"?>
<model unit="millimeter" xml:lang="en-US" xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02">
  <metadata name="Application">MiniAppHub 3D Token Generator</metadata>
  <resources>
    <basematerials id="1">
      <base name="Base Filament" displaycolor="${baseColor}" />
      <base name="Detail Filament" displaycolor="${accentColor}" />
    </basematerials>
${objectBlocks.join('\n')}
  </resources>
  <build>
${buildItems.join('\n')}
  </build>
</model>`;

    return buildZipArchive([
        { name: '[Content_Types].xml', data: CONTENT_TYPES_XML },
        { name: '_rels/.rels', data: RELS_XML },
        { name: '3D/3dmodel.model', data: modelXml }
    ]);
}
