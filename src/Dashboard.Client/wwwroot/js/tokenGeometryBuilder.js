import * as THREE from 'https://esm.sh/three@0.179.0';
import { SVGLoader } from 'https://esm.sh/three@0.179.0/examples/jsm/loaders/SVGLoader.js';
import { TextGeometry } from 'https://esm.sh/three@0.179.0/examples/jsm/geometries/TextGeometry.js';
import { mergeGeometries } from 'https://esm.sh/three@0.179.0/examples/jsm/utils/BufferGeometryUtils.js';
import { Brush, Evaluator, SUBTRACTION } from 'https://esm.sh/three-bvh-csg@0.0.19?deps=three@0.179.0';

const OVERLAP_MM = 0.05;
const MIN_HALF_BASE_MM = 1.2;
const MIN_SOLID_WALL_MM = 0.6;
const MIN_USABLE_PEG_MM = 0.4;
const RASTER_GRID_SIZE = 84;

const BUILT_IN_SVG_ICONS = {
    star: `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><path d="M50 6 L62.5 34.5 L93.5 37.5 L70 58 L77 88.5 L50 72.5 L23 88.5 L30 58 L6.5 37.5 L37.5 34.5 Z" fill="#000"/></svg>`,
    shield: `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><path d="M50 6 L88 20 V49 C88 73 70 88 50 95 C30 88 12 73 12 49 V20 Z M50 18 L24 27.5 V49 C24 66 36 77 50 83 C64 77 76 66 76 49 V27.5 Z" fill="#000"/></svg>`,
    gear: `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><path d="M43 6 H57 L60 18 C64 19.3 67.7 21.1 71 23.5 L82 17.5 L91.5 27 L85.5 38 C87.9 41.3 89.7 45 91 49 L103 52 V66 L91 69 C89.7 73 87.9 76.7 85.5 80 L91.5 91 L82 100.5 L71 94.5 C67.7 96.9 64 98.7 60 100 L57 112 H43 L40 100 C36 98.7 32.3 96.9 29 94.5 L18 100.5 L8.5 91 L14.5 80 C12.1 76.7 10.3 73 9 69 L-3 66 V52 L9 49 C10.3 45 12.1 41.3 14.5 38 L8.5 27 L18 17.5 L29 23.5 C32.3 21.1 36 19.3 40 18 Z M50 38 A21 21 0 1 0 50 80 A21 21 0 1 0 50 38 Z" fill="#000"/></svg>`
};

const csgEvaluator = new Evaluator();
csgEvaluator.useGroups = false;
csgEvaluator.attributes = ['position', 'normal'];

function round4(value) {
    return Math.round(value * 10000) / 10000;
}

function clamp(value, min, max) {
    return Math.min(max, Math.max(min, Number.isFinite(value) ? value : min));
}

function computeFaceEngraveDepth(face) {
    if (!face) return 0;
    const textEngrave = Math.max(0, -(face.textDepthMm ?? 0));
    const artEngrave = face.enabled && !face.useHeightmap ? Math.max(0, -(face.depthMm ?? 0)) : 0;
    return Math.max(textEngrave, artEngrave);
}

/**
 * Mirrors C# TokenPresetValidator.Evaluate so JS geometry and UI warnings agree identically.
 */
export function evaluateSafety(preset) {
    const thicknessMm = clamp(preset.thicknessMm ?? 4.0, 2.4, 12.0);
    const halfBaseHeightMm = round4(Math.max(MIN_HALF_BASE_MM, thicknessMm / 2.0));

    const maxEngrave = Math.max(
        computeFaceEngraveDepth(preset.frontFace),
        computeFaceEngraveDepth(preset.backFace)
    );
    const maxSafeSocketDepthMm = round4(Math.max(0, halfBaseHeightMm - maxEngrave - MIN_SOLID_WALL_MM));

    const split = preset.splitBody ?? { enabled: true, pinCount: 2, pinDiameterMm: 3.2, pinHeightMm: 1.4, clearanceToleranceMm: 0.2, partSpacingMm: 6.0 };
    const pinCount = Math.round(clamp(split.pinCount ?? 2, 0, 4));
    if (!split.enabled || pinCount === 0) {
        return {
            halfBaseHeightMm,
            maxSafeSocketDepthMm,
            effectiveSocketDepthMm: 0,
            effectivePegHeightMm: 0,
            hasUsablePins: false,
            warningMessage: null
        };
    }

    const clearance = clamp(split.clearanceToleranceMm ?? 0.2, 0.05, 0.5);
    const pinHeight = clamp(split.pinHeightMm ?? 1.4, 0.6, 4.0);
    const requestedSocket = round4(pinHeight / 2.0 + clearance);
    const effectiveSocketDepthMm = round4(clamp(requestedSocket, 0, maxSafeSocketDepthMm));
    const effectivePegHeightMm = round4(Math.max(0, 2.0 * (effectiveSocketDepthMm - clearance)));

    if (effectivePegHeightMm < MIN_USABLE_PEG_MM) {
        return {
            halfBaseHeightMm,
            maxSafeSocketDepthMm,
            effectiveSocketDepthMm: 0,
            effectivePegHeightMm: 0,
            hasUsablePins: false,
            warningMessage: `Half thickness (${halfBaseHeightMm.toFixed(2)} mm) leaves too little wall for alignment sockets; pins omitted.`
        };
    }

    const isClamped = effectiveSocketDepthMm < requestedSocket;
    return {
        halfBaseHeightMm,
        maxSafeSocketDepthMm,
        effectiveSocketDepthMm,
        effectivePegHeightMm,
        hasUsablePins: true,
        warningMessage: isClamped
            ? `Alignment sockets clamped to ${effectiveSocketDepthMm.toFixed(2)} mm (pegs shrunk to ${effectivePegHeightMm.toFixed(2)} mm).`
            : null
    };
}

/**
 * Strips extra attributes and converts to clean non-indexed position+normal geometry for reliable merging and CSG.
 */
function normalizeGeometry(geom) {
    const nonIndexed = geom.index ? geom.toNonIndexed() : geom.clone();
    for (const attr of Object.keys(nonIndexed.attributes)) {
        if (attr !== 'position' && attr !== 'normal') {
            nonIndexed.deleteAttribute(attr);
        }
    }
    if (!nonIndexed.attributes.normal) {
        nonIndexed.computeVertexNormals();
    }
    nonIndexed.clearGroups();
    return nonIndexed;
}

function mergeNormalized(geometries) {
    if (!geometries || geometries.length === 0) {
        return null;
    }
    const normalized = geometries.map(normalizeGeometry);
    const merged = mergeGeometries(normalized, false);
    for (const g of normalized) {
        g.dispose();
    }
    return merged;
}

function createZUpCylinder(radius, height, radialSegments = 96, zStart = 0) {
    const geom = new THREE.CylinderGeometry(radius, radius, height, radialSegments);
    geom.rotateX(Math.PI / 2);
    geom.translate(0, 0, zStart + height / 2);
    return normalizeGeometry(geom);
}

function createOuterRimGeometry(outerRadius, rimWidthMm, zStart, height) {
    const innerRadius = Math.max(1.0, outerRadius - rimWidthMm);
    const shape = new THREE.Shape();
    shape.absarc(0, 0, outerRadius, 0, Math.PI * 2, false);
    const hole = new THREE.Path();
    hole.absarc(0, 0, innerRadius, 0, Math.PI * 2, true);
    shape.holes.push(hole);

    const geom = new THREE.ExtrudeGeometry(shape, {
        depth: height,
        bevelEnabled: false,
        curveSegments: 96
    });
    geom.translate(0, 0, zStart);
    return normalizeGeometry(geom);
}

function buildCurvedArcTextGeometries(text, font, textRadius, textSize, extrudeDepth, zStart, isTopArc) {
    const trimmed = (text ?? '').trim();
    if (!trimmed || !font || extrudeDepth <= 0) {
        return [];
    }

    const chars = Array.from(trimmed);
    const glyphMetrics = chars.map((ch) => {
        if (ch === ' ') {
            return { ch, geom: null, width: textSize * 0.42 };
        }
        const g = new TextGeometry(ch, {
            font,
            size: textSize,
            depth: extrudeDepth,
            curveSegments: 6,
            bevelEnabled: false
        });
        g.computeBoundingBox();
        const bb = g.boundingBox;
        const width = bb ? Math.max(0.2, bb.max.x - bb.min.x) : textSize * 0.6;
        const height = bb ? bb.max.y - bb.min.y : textSize;
        if (bb) {
            g.translate(-(bb.min.x + width / 2), -(bb.min.y + height / 2), 0);
        }
        return { ch, geom: g, width };
    });

    const letterGap = textSize * 0.16;
    const totalArcLen = glyphMetrics.reduce((acc, m, idx) => acc + m.width + (idx > 0 ? letterGap : 0), 0);
    if (totalArcLen <= 0) {
        return [];
    }

    const maxArcRad = (150 * Math.PI) / 180;
    const rawTotalAngle = totalArcLen / textRadius;
    const compression = rawTotalAngle > maxArcRad ? maxArcRad / rawTotalAngle : 1.0;
    const totalAngle = rawTotalAngle * compression;

    const placed = [];
    let cursor = 0;

    for (let i = 0; i < glyphMetrics.length; i++) {
        const m = glyphMetrics[i];
        const centerDist = cursor + m.width / 2;
        const angleOffset = (centerDist / textRadius) * compression;

        if (m.geom) {
            let theta;
            let rotZ;
            if (isTopArc) {
                // Top arc sweeps clockwise from left of 12 o'clock to right of 12 o'clock
                theta = Math.PI / 2 + totalAngle / 2 - angleOffset;
                rotZ = theta - Math.PI / 2;
            } else {
                // Bottom arc sweeps counter-clockwise from 8 o'clock to 4 o'clock so text reads upright left-to-right
                theta = -Math.PI / 2 - totalAngle / 2 + angleOffset;
                rotZ = theta + Math.PI / 2;
            }

            if (compression < 1.0) {
                m.geom.scale(compression, 1, 1);
            }
            m.geom.rotateZ(rotZ);
            m.geom.translate(
                textRadius * Math.cos(theta),
                textRadius * Math.sin(theta),
                zStart
            );
            placed.push(normalizeGeometry(m.geom));
            m.geom.dispose();
        }

        cursor += m.width + letterGap;
    }

    return placed;
}

function flipGeometryYPreservingWinding(geom) {
    const nonIndexed = normalizeGeometry(geom);
    const pos = nonIndexed.attributes.position;
    for (let i = 0; i < pos.count; i++) {
        pos.setY(i, -pos.getY(i));
    }
    // Swap triangle vertices (i+1, i+2) to restore outward winding after negative Y reflection
    for (let i = 0; i < pos.count; i += 3) {
        const x1 = pos.getX(i + 1), y1 = pos.getY(i + 1), z1 = pos.getZ(i + 1);
        pos.setXYZ(i + 1, pos.getX(i + 2), pos.getY(i + 2), pos.getZ(i + 2));
        pos.setXYZ(i + 2, x1, y1, z1);
    }
    pos.needsUpdate = true;
    nonIndexed.computeVertexNormals();
    return nonIndexed;
}

function decodeSvgDataUri(dataUri) {
    const commaIdx = dataUri.indexOf(',');
    if (commaIdx < 0) return null;
    const header = dataUri.slice(0, commaIdx);
    const payload = dataUri.slice(commaIdx + 1);
    try {
        if (header.includes(';base64')) {
            const binary = atob(payload);
            const bytes = Uint8Array.from(binary, (c) => c.charCodeAt(0));
            return new TextDecoder('utf-8').decode(bytes);
        }
        return decodeURIComponent(payload);
    } catch {
        return null;
    }
}

function buildSvgArtworkGeometry(svgMarkup, targetDiameterMm, extrudeDepth, zStart) {
    if (!svgMarkup || extrudeDepth <= 0) return null;

    const loader = new SVGLoader();
    const parsed = loader.parse(svgMarkup);
    const shapes = [];

    for (const path of parsed.paths) {
        const fill = path.userData?.style?.fill;
        if (fill === 'none') continue;
        const pathShapes = SVGLoader.createShapes(path);
        for (const s of pathShapes) {
            shapes.push(s);
        }
    }

    if (shapes.length === 0) return null;

    const extruded = [];
    for (const shape of shapes) {
        const g = new THREE.ExtrudeGeometry(shape, {
            depth: extrudeDepth,
            bevelEnabled: false,
            curveSegments: 10
        });
        extruded.push(g);
    }

    const combined = mergeNormalized(extruded);
    for (const g of extruded) g.dispose();
    if (!combined) return null;

    const flipped = flipGeometryYPreservingWinding(combined);
    combined.dispose();

    flipped.computeBoundingBox();
    const bb = flipped.boundingBox;
    if (!bb) return flipped;

    const sizeX = Math.max(0.001, bb.max.x - bb.min.x);
    const sizeY = Math.max(0.001, bb.max.y - bb.min.y);
    const scale = targetDiameterMm / Math.max(sizeX, sizeY);
    const centerX = (bb.min.x + bb.max.x) / 2;
    const centerY = (bb.min.y + bb.max.y) / 2;

    flipped.translate(-centerX, -centerY, -bb.min.z);
    flipped.scale(scale, scale, 1);
    flipped.translate(0, 0, zStart);
    flipped.computeVertexNormals();
    return flipped;
}

function loadImageElement(dataUri) {
    return new Promise((resolve, reject) => {
        const img = new Image();
        img.onload = () => resolve(img);
        img.onerror = () => reject(new Error('Failed to decode uploaded raster image.'));
        img.src = dataUri;
    });
}

async function sampleRasterGrid(dataUri, gridSize, invert) {
    const img = await loadImageElement(dataUri);
    const canvas = document.createElement('canvas');
    canvas.width = gridSize;
    canvas.height = gridSize;
    const ctx = canvas.getContext('2d', { willReadFrequently: true });
    if (!ctx) return null;

    ctx.clearRect(0, 0, gridSize, gridSize);
    const aspect = img.width / Math.max(1, img.height);
    let drawW = gridSize;
    let drawH = gridSize;
    let offsetX = 0;
    let offsetY = 0;
    if (aspect > 1) {
        drawH = gridSize / aspect;
        offsetY = (gridSize - drawH) / 2;
    } else if (aspect < 1) {
        drawW = gridSize * aspect;
        offsetX = (gridSize - drawW) / 2;
    }
    ctx.drawImage(img, offsetX, offsetY, drawW, drawH);

    const pixels = ctx.getImageData(0, 0, gridSize, gridSize).data;
    const values = new Float32Array(gridSize * gridSize);
    const half = (gridSize - 1) / 2;

    for (let y = 0; y < gridSize; y++) {
        for (let x = 0; x < gridSize; x++) {
            const dx = (x - half) / half;
            const dy = (y - half) / half;
            if (dx * dx + dy * dy > 1.0) {
                values[y * gridSize + x] = 0;
                continue;
            }
            const idx = (y * gridSize + x) * 4;
            const alpha = pixels[idx + 3] / 255;
            if (alpha < 0.15) {
                values[y * gridSize + x] = 0;
                continue;
            }
            const lum = (0.299 * pixels[idx] + 0.587 * pixels[idx + 1] + 0.114 * pixels[idx + 2]) / 255;
            const adjusted = invert ? 1.0 - lum : lum;
            values[y * gridSize + x] = adjusted * alpha;
        }
    }

    return values;
}

async function buildRasterSilhouetteGeometry(dataUri, targetDiameterMm, extrudeDepth, zStart, invert, forSubtraction = false) {
    const values = await sampleRasterGrid(dataUri, RASTER_GRID_SIZE, invert);
    if (!values || extrudeDepth <= 0) return null;

    const cellMm = targetDiameterMm / RASTER_GRID_SIZE;
    const halfSpan = targetDiameterMm / 2;
    const pad = forSubtraction ? 0 : 0.005;
    const boxes = [];

    for (let y = 0; y < RASTER_GRID_SIZE; y++) {
        let runStart = -1;
        for (let x = 0; x <= RASTER_GRID_SIZE; x++) {
            const active = x < RASTER_GRID_SIZE && values[y * RASTER_GRID_SIZE + x] >= 0.45;
            if (active && runStart < 0) {
                runStart = x;
            } else if (!active && runStart >= 0) {
                const runLen = x - runStart;
                const width = runLen * cellMm + pad;
                const height = cellMm + pad;
                const cx = -halfSpan + (runStart + runLen / 2) * cellMm;
                const cy = halfSpan - (y + 0.5) * cellMm;
                const box = new THREE.BoxGeometry(width, height, extrudeDepth);
                box.translate(cx, cy, zStart + extrudeDepth / 2);
                boxes.push(box);
                runStart = -1;
            }
        }
    }

    if (boxes.length === 0) return null;
    const merged = mergeNormalized(boxes);
    for (const b of boxes) b.dispose();
    return merged;
}

async function buildRasterHeightmapGeometry(dataUri, targetDiameterMm, extrudeDepth, zStart, invert) {
    const N = RASTER_GRID_SIZE;
    const values = await sampleRasterGrid(dataUri, N, invert);
    if (!values || extrudeDepth <= 0) return null;

    // Clamp tiny values to exact 0 so active/inactive boundary transitions meet cleanly at zStart
    for (let i = 0; i < values.length; i++) {
        if (values[i] <= 0.01) values[i] = 0;
    }

    const cellMm = targetDiameterMm / (N - 1);
    const halfSpan = targetDiameterMm / 2;
    const positions = [];
    const indices = [];

    // Top grid vertices: 0 .. N*N-1
    for (let y = 0; y < N; y++) {
        for (let x = 0; x < N; x++) {
            const px = -halfSpan + x * cellMm;
            const py = halfSpan - y * cellMm;
            const pz = zStart + values[y * N + x] * extrudeDepth;
            positions.push(px, py, pz);
        }
    }

    // Bottom flat cap vertices: N*N .. 2*N*N-1
    const baseOffset = N * N;
    for (let y = 0; y < N; y++) {
        for (let x = 0; x < N; x++) {
            const px = -halfSpan + x * cellMm;
            const py = halfSpan - y * cellMm;
            positions.push(px, py, zStart);
        }
    }

    const activeQuads = new Uint8Array((N - 1) * (N - 1));

    // Top surface (+Z outward) & Bottom cap (-Z outward)
    for (let y = 0; y < N - 1; y++) {
        for (let x = 0; x < N - 1; x++) {
            const a = y * N + x;
            const b = a + 1;
            const c = (y + 1) * N + x;
            const d = c + 1;
            if (values[a] === 0 && values[b] === 0 && values[c] === 0 && values[d] === 0) {
                continue;
            }
            activeQuads[y * (N - 1) + x] = 1;
            // Top (+Z)
            indices.push(a, c, b);
            indices.push(b, c, d);
            // Bottom (-Z)
            indices.push(baseOffset + a, baseOffset + b, baseOffset + c);
            indices.push(baseOffset + b, baseOffset + d, baseOffset + c);
        }
    }

    if (indices.length === 0) return null;

    // Emit outward-wound vertical boundary walls wherever an active quad borders an inactive quad (or grid edge)
    // Normal of (t0, b0, t1) is (b0 - t0) x (t1 - t0) = (0,0,-1) x (dx,dy,0) = (dy, -dx, 0)
    const addOutwardWall = (t0, t1) => {
        if (values[t0] === 0 && values[t1] === 0) return;
        const b0 = baseOffset + t0;
        const b1 = baseOffset + t1;
        indices.push(t0, b0, t1);
        indices.push(t1, b0, b1);
    };

    const isActive = (qx, qy) =>
        qx >= 0 && qx < N - 1 && qy >= 0 && qy < N - 1 && activeQuads[qy * (N - 1) + qx] === 1;

    for (let y = 0; y < N - 1; y++) {
        for (let x = 0; x < N - 1; x++) {
            if (!isActive(x, y)) continue;
            const a = y * N + x;
            const b = a + 1;
            const c = (y + 1) * N + x;
            const d = c + 1;

            if (!isActive(x, y - 1)) addOutwardWall(b, a); // Top edge (+Y outward)
            if (!isActive(x, y + 1)) addOutwardWall(c, d); // Bottom edge (-Y outward)
            if (!isActive(x - 1, y)) addOutwardWall(a, c); // Left edge (-X outward)
            if (!isActive(x + 1, y)) addOutwardWall(d, b); // Right edge (+X outward)
        }
    }

    const geom = new THREE.BufferGeometry();
    geom.setAttribute('position', new THREE.Float32BufferAttribute(positions, 3));
    geom.setIndex(indices);
    geom.computeVertexNormals();
    const normalized = normalizeGeometry(geom);
    geom.dispose();
    return normalized;
}

function subtractGeometriesFromBase(baseGeometry, cutterGeometries) {
    if (!cutterGeometries || cutterGeometries.length === 0) {
        return baseGeometry;
    }

    let currentBrush = new Brush(baseGeometry);
    currentBrush.updateMatrixWorld();

    for (const cutter of cutterGeometries) {
        try {
            const cutterBrush = new Brush(cutter);
            cutterBrush.updateMatrixWorld();
            const nextBrush = csgEvaluator.evaluate(currentBrush, cutterBrush, SUBTRACTION);
            if (currentBrush.geometry !== baseGeometry) {
                currentBrush.geometry.dispose();
            }
            currentBrush = nextBrush;
        } catch (err) {
            console.warn('CSG subtraction skipped for degenerate cutter:', err);
        } finally {
            cutter.dispose();
        }
    }

    const resultGeom = normalizeGeometry(currentBrush.geometry);
    if (currentBrush.geometry !== baseGeometry) {
        currentBrush.geometry.dispose();
    }
    baseGeometry.dispose();
    return resultGeom;
}

function createPinSocketCutters(preset, safety, isBackHalf) {
    const split = preset.splitBody;
    if (!split?.enabled || !safety.hasUsablePins || split.pinCount <= 0) {
        return [];
    }

    const outerRadius = preset.diameterMm / 2;
    const innerRadius = Math.max(4, outerRadius - preset.rimWidthMm);
    const pinRadius = split.pinDiameterMm / 2;
    const socketRadius = pinRadius + split.clearanceToleranceMm;
    const pinRingRadius = Math.max(split.pinDiameterMm * 1.4, innerRadius * 0.45);
    const maxRing = Math.max(socketRadius + 1.0, innerRadius - socketRadius - 1.0);
    const ringR = Math.min(pinRingRadius, maxRing);

    const cutters = [];
    for (let i = 0; i < split.pinCount; i++) {
        const theta = (i * Math.PI * 2) / split.pinCount;
        let x = split.pinCount === 1 ? 0 : ringR * Math.cos(theta);
        const y = split.pinCount === 1 ? 0 : ringR * Math.sin(theta);

        // Mirror X on Back Half so flipping Back Half 180° around Y aligns every socket bottom-to-bottom
        if (isBackHalf) {
            x = -x;
        }

        const cutter = createZUpCylinder(socketRadius, safety.effectiveSocketDepthMm + OVERLAP_MM, 40, -OVERLAP_MM);
        cutter.translate(x, y, 0);
        cutters.push(cutter);
    }

    return cutters;
}

export function buildAlignmentPegs(preset, safety) {
    const split = preset.splitBody;
    if (!split?.enabled || !safety.hasUsablePins || split.pinCount <= 0) {
        return null;
    }

    const radius = split.pinDiameterMm / 2;
    const height = safety.effectivePegHeightMm;
    const chamfer = Math.min(0.22, height * 0.2, radius * 0.25);

    const points = [
        new THREE.Vector2(0.001, 0),
        new THREE.Vector2(Math.max(0.1, radius - chamfer), 0),
        new THREE.Vector2(radius, chamfer),
        new THREE.Vector2(radius, Math.max(chamfer, height - chamfer)),
        new THREE.Vector2(Math.max(0.1, radius - chamfer), height),
        new THREE.Vector2(0.001, height)
    ];

    const pegTemplate = new THREE.LatheGeometry(points, 36);
    pegTemplate.rotateX(Math.PI / 2);

    const spacing = split.pinDiameterMm + Math.max(3.0, split.partSpacingMm * 0.6);
    const startX = -((split.pinCount - 1) * spacing) / 2;
    const pegs = [];

    for (let i = 0; i < split.pinCount; i++) {
        const peg = normalizeGeometry(pegTemplate);
        peg.translate(startX + i * spacing, 0, 0);
        pegs.push(peg);
    }
    pegTemplate.dispose();

    return mergeNormalized(pegs);
}

async function buildFaceArtwork(face, innerDiameterMm, halfBaseHeightMm) {
    if (!face?.enabled) {
        return { emboss: null, engrave: null };
    }

    const targetDiameter = Math.max(4, innerDiameterMm * clamp(face.scale ?? 0.55, 0.2, 0.95));
    const rawDepth = face.useHeightmap ? Math.max(0, face.depthMm ?? 0.8) : (face.depthMm ?? 0.8);
    if (Math.abs(rawDepth) < 0.02) {
        return { emboss: null, engrave: null };
    }

    const isEmboss = rawDepth > 0;
    const absDepth = Math.abs(rawDepth);
    const zStart = isEmboss ? halfBaseHeightMm - OVERLAP_MM : halfBaseHeightMm - absDepth;
    const extrudeDepth = absDepth + OVERLAP_MM;

    let artworkGeom = null;

    if (face.assetDataUri && face.assetDataUri.startsWith('data:image/svg+xml')) {
        const svgText = decodeSvgDataUri(face.assetDataUri);
        if (svgText) {
            artworkGeom = buildSvgArtworkGeometry(svgText, targetDiameter, extrudeDepth, zStart);
        }
    } else if (face.assetDataUri && face.assetDataUri.startsWith('data:image/')) {
        artworkGeom = face.useHeightmap
            ? await buildRasterHeightmapGeometry(face.assetDataUri, targetDiameter, extrudeDepth, zStart, Boolean(face.invertHeightmap))
            : await buildRasterSilhouetteGeometry(face.assetDataUri, targetDiameter, extrudeDepth, zStart, Boolean(face.invertHeightmap), !isEmboss);
    } else if (face.builtInIcon && BUILT_IN_SVG_ICONS[face.builtInIcon]) {
        artworkGeom = buildSvgArtworkGeometry(BUILT_IN_SVG_ICONS[face.builtInIcon], targetDiameter, extrudeDepth, zStart);
    }

    return isEmboss ? { emboss: artworkGeom, engrave: null } : { emboss: null, engrave: artworkGeom };
}

export async function buildFaceHalf(preset, face, font, isBackHalf, safety) {
    const outerRadius = preset.diameterMm / 2;
    const innerRadius = Math.max(4, outerRadius - preset.rimWidthMm);
    const effectiveRimWidth = Math.max(0.5, outerRadius - innerRadius);
    const halfBaseHeight = safety.halfBaseHeightMm;

    // Inner base disc nests slightly inside the outer rim wall so the outer edge is 100% detail color from Z = 0 up
    const baseDiscRadius = Math.min(outerRadius - 0.05, innerRadius + OVERLAP_MM);
    let baseGeom = createZUpCylinder(baseDiscRadius, halfBaseHeight, 96, 0);
    const accentParts = [];
    const subtractParts = [];

    // 1. Full-depth outer rim (Z = 0 to halfBaseHeight + rimReliefMm) so assembled coin edges are one continuous detail color
    const rimTotalHeight = halfBaseHeight + Math.max(0, preset.rimReliefMm ?? 0);
    accentParts.push(
        createOuterRimGeometry(outerRadius, effectiveRimWidth, 0, rimTotalHeight)
    );

    // 2. Curved top & bottom rim text
    const textSize = clamp(face?.textSizeMm ?? 2.8, 1.5, 8.0);
    const textDepth = face?.textDepthMm ?? 0.8;
    const textRadius = Math.max(4, innerRadius - textSize * 0.72);
    if (Math.abs(textDepth) >= 0.02 && font) {
        const isEmboss = textDepth > 0;
        const absDepth = Math.abs(textDepth);
        const zStart = isEmboss ? halfBaseHeight - OVERLAP_MM : halfBaseHeight - absDepth;
        const extrudeDepth = absDepth + OVERLAP_MM;

        const topChars = buildCurvedArcTextGeometries(face?.topRimText, font, textRadius, textSize, extrudeDepth, zStart, true);
        const bottomChars = buildCurvedArcTextGeometries(face?.bottomRimText, font, textRadius, textSize, extrudeDepth, zStart, false);

        for (const g of [...topChars, ...bottomChars]) {
            if (isEmboss) {
                accentParts.push(g);
            } else {
                subtractParts.push(g);
            }
        }
    }

    // 3. Center face artwork (built-in SVG, uploaded SVG, or raster silhouette/heightmap)
    const art = await buildFaceArtwork(face, innerRadius * 2, halfBaseHeight);
    if (art.emboss) accentParts.push(art.emboss);
    if (art.engrave) subtractParts.push(art.engrave);

    // 4. Underside alignment pin sockets (Z = 0 face)
    const socketCutters = createPinSocketCutters(preset, safety, isBackHalf);
    subtractParts.push(...socketCutters);

    // 5. Apply CSG subtractions to the base disc
    if (subtractParts.length > 0) {
        baseGeom = subtractGeometriesFromBase(baseGeom, subtractParts);
    }

    const accentGeom = mergeNormalized(accentParts);
    for (const g of accentParts) g.dispose();

    const exportGeoms = [baseGeom.clone()];
    if (accentGeom) exportGeoms.push(accentGeom.clone());
    const mergedExportGeometry = mergeNormalized(exportGeoms);
    for (const g of exportGeoms) g.dispose();

    const triangleCount = Math.floor((mergedExportGeometry?.attributes.position.count ?? 0) / 3);

    return {
        baseGeometry: baseGeom,
        accentGeometry: accentGeom,
        mergedExportGeometry,
        triangleCount
    };
}

/**
 * Downscales an uploaded raster Data URI onto an offscreen canvas (maxSize x maxSize PNG)
 * so saved presets stay compact and well within Azure Table Storage's entity size limits.
 */
export async function normalizeRasterDataUri(dataUri, maxSize = 256) {
    const img = await loadImageElement(dataUri);
    const maxDim = Math.max(img.width, img.height, 1);
    const scale = maxDim > maxSize ? maxSize / maxDim : 1;
    const width = Math.max(1, Math.round(img.width * scale));
    const height = Math.max(1, Math.round(img.height * scale));

    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const ctx = canvas.getContext('2d');
    if (!ctx) return dataUri;

    ctx.clearRect(0, 0, width, height);
    ctx.drawImage(img, 0, 0, width, height);
    return canvas.toDataURL('image/png');
}
