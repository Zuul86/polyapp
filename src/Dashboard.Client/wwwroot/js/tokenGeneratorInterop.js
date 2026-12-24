import * as THREE from 'https://esm.sh/three@0.179.0';
import { OrbitControls } from 'https://esm.sh/three@0.179.0/examples/jsm/controls/OrbitControls.js';
import { STLExporter } from 'https://esm.sh/three@0.179.0/examples/jsm/exporters/STLExporter.js';
import { FontLoader } from 'https://esm.sh/three@0.179.0/examples/jsm/loaders/FontLoader.js';
import {
    buildAlignmentPegs,
    buildFaceHalf,
    evaluateSafety,
    normalizeRasterDataUri
} from './tokenGeometryBuilder.js';
import { buildMultiColor3MfBytes } from './threeMfExporter.js';

const LOCAL_FONT_URL = './fonts/helvetiker_bold.typeface.json';
const CDN_FONT_URL = 'https://esm.sh/three@0.179.0/examples/fonts/helvetiker_bold.typeface.json';

let renderer = null;
let scene = null;
let camera = null;
let controls = null;
let resizeObserver = null;
let animationFrameId = null;
let containerElement = null;
let loadedFont = null;
let displayRoot = null;
let buildPlateGrid = null;
let buildGeneration = 0;

// Raw Z-up export meshes (Z = 0 build plate) kept separate from the Y-up preview rotation
let exportMeshes = {
    front: null,
    back: null,
    pegs: null,
    plate: null,
    combined: null
};

// Separated color geometries for multi-material 3MF export (owned here; disposed on clearBuiltMeshes)
let exportColorData = null;

async function ensureFontLoaded() {
    if (loadedFont) return loadedFont;

    const loader = new FontLoader();
    try {
        const res = await fetch(LOCAL_FONT_URL);
        if (res.ok) {
            loadedFont = loader.parse(await res.json());
            return loadedFont;
        }
    } catch {
        // Fall through to CDN font
    }

    const cdnRes = await fetch(CDN_FONT_URL);
    loadedFont = loader.parse(await cdnRes.json());
    return loadedFont;
}

function disposeObject3D(obj) {
    if (!obj) return;
    obj.traverse((child) => {
        if (child.geometry) {
            child.geometry.dispose();
        }
        if (child.material) {
            if (Array.isArray(child.material)) {
                child.material.forEach((m) => m.dispose());
            } else {
                child.material.dispose();
            }
        }
    });
}

function clearBuiltMeshes() {
    if (displayRoot) {
        while (displayRoot.children.length > 0) {
            const child = displayRoot.children[0];
            displayRoot.remove(child);
            disposeObject3D(child);
        }
    }

    for (const key of Object.keys(exportMeshes)) {
        if (exportMeshes[key]) {
            disposeObject3D(exportMeshes[key]);
            exportMeshes[key] = null;
        }
    }

    if (exportColorData) {
        exportColorData.frontBase?.dispose();
        exportColorData.frontAccent?.dispose();
        exportColorData.backBase?.dispose();
        exportColorData.backAccent?.dispose();
        exportColorData.pegs?.dispose();
        exportColorData = null;
    }
}

function makePreviewGroup(half, baseMat, accentMat) {
    const group = new THREE.Group();
    if (half.baseGeometry) {
        const baseMesh = new THREE.Mesh(half.baseGeometry, baseMat);
        baseMesh.castShadow = true;
        baseMesh.receiveShadow = true;
        group.add(baseMesh);
    }
    if (half.accentGeometry) {
        const accentMesh = new THREE.Mesh(half.accentGeometry, accentMat);
        accentMesh.castShadow = true;
        accentMesh.receiveShadow = true;
        group.add(accentMesh);
    }
    return group;
}

function renderLoop() {
    if (!renderer || !scene || !camera) return;
    animationFrameId = requestAnimationFrame(renderLoop);
    controls?.update();
    renderer.render(scene, camera);
}

function resizeRenderer() {
    if (!renderer || !camera || !containerElement) return;
    const width = Math.max(300, containerElement.clientWidth || 640);
    const height = Math.max(360, containerElement.clientHeight || 520);
    camera.aspect = width / height;
    camera.updateProjectionMatrix();
    renderer.setSize(width, height, false);
}

export async function initScene(container, initialPreset, viewMode = 'plate') {
    dispose();
    containerElement = container;

    scene = new THREE.Scene();
    scene.background = new THREE.Color('#0b1120');

    const width = Math.max(300, container.clientWidth || 640);
    const height = Math.max(360, container.clientHeight || 520);
    camera = new THREE.PerspectiveCamera(40, width / height, 0.5, 1200);
    camera.position.set(0, 88, 92);

    renderer = new THREE.WebGLRenderer({ antialias: true, powerPreference: 'high-performance' });
    renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    renderer.setSize(width, height, false);
    renderer.domElement.style.width = '100%';
    renderer.domElement.style.height = '100%';
    renderer.domElement.style.display = 'block';
    container.innerHTML = '';
    container.appendChild(renderer.domElement);

    controls = new OrbitControls(camera, renderer.domElement);
    controls.enableDamping = true;
    controls.dampingFactor = 0.08;
    controls.minDistance = 22;
    controls.maxDistance = 350;
    controls.target.set(0, 2, 0);

    // Studio lighting tuned for crisp relief contrast
    scene.add(new THREE.HemisphereLight('#f8fafc', '#1e293b', 0.95));

    const keyLight = new THREE.DirectionalLight('#ffffff', 1.35);
    keyLight.position.set(60, 120, 80);
    scene.add(keyLight);

    const fillLight = new THREE.DirectionalLight('#93c5fd', 0.6);
    fillLight.position.set(-70, 50, -60);
    scene.add(fillLight);

    const rimLight = new THREE.DirectionalLight('#fde68a', 0.35);
    rimLight.position.set(0, -60, -80);
    scene.add(rimLight);

    // Virtual Bambu A1 build plate grid (256mm x 256mm, 16mm divisions)
    buildPlateGrid = new THREE.GridHelper(256, 16, '#38bdf8', '#1e293b');
    buildPlateGrid.position.y = -0.02;
    scene.add(buildPlateGrid);

    // Preview root converts Z-up 3D-printing meshes into Three.js Y-up display space
    displayRoot = new THREE.Group();
    displayRoot.rotation.x = -Math.PI / 2;
    scene.add(displayRoot);

    resizeObserver = new ResizeObserver(() => resizeRenderer());
    resizeObserver.observe(container);

    renderLoop();
    return await updateToken(initialPreset, viewMode);
}

function disposeHalfResources(half) {
    if (!half) return;
    half.baseGeometry?.dispose();
    half.accentGeometry?.dispose();
    half.mergedExportGeometry?.dispose();
}

export async function updateToken(preset, viewMode = 'plate') {
    const startMs = performance.now();
    const myGen = ++buildGeneration;
    const font = await ensureFontLoaded();
    const safety = evaluateSafety(preset);

    const frontHalf = await buildFaceHalf(preset, preset.frontFace, font, false, safety);
    const backHalf = await buildFaceHalf(preset, preset.backFace, font, true, safety);
    const pegsGeom = buildAlignmentPegs(preset, safety);

    // Discard stale or post-dispose builds without corrupting the live scene or leaking GPU memory
    if (myGen !== buildGeneration || !displayRoot) {
        disposeHalfResources(frontHalf);
        disposeHalfResources(backHalf);
        pegsGeom?.dispose();
        return {
            triangleCount: 0,
            rebuildDurationMs: Math.round(performance.now() - startMs),
            halfThicknessMm: safety.halfBaseHeightMm,
            effectiveSocketDepthMm: safety.effectiveSocketDepthMm,
            effectivePegHeightMm: safety.effectivePegHeightMm,
            hasUsablePins: safety.hasUsablePins,
            warningMessage: safety.warningMessage
        };
    }

    clearBuiltMeshes();

    const baseMat = new THREE.MeshStandardMaterial({
        color: preset.baseColorHex || '#1d70d6',
        roughness: 0.45,
        metalness: 0.08
    });
    const accentMat = new THREE.MeshStandardMaterial({
        color: preset.accentColorHex || '#facc15',
        roughness: 0.38,
        metalness: 0.12
    });
    const pegMat = new THREE.MeshStandardMaterial({
        color: '#94a3b8',
        roughness: 0.5,
        metalness: 0.05
    });

    const diameter = preset.diameterMm ?? 40;
    const spacing = preset.splitBody?.partSpacingMm ?? 6;
    const offsetX = diameter / 2 + spacing / 2;
    const pegOffsetY = -(diameter / 2 + Math.max(6, spacing));

    // Populate preview scene according to viewMode & splitBody.enabled
    const isSplit = preset.splitBody?.enabled !== false;
    const effectiveMode = isSplit ? viewMode : 'assembled';

    if (buildPlateGrid) {
        buildPlateGrid.visible = effectiveMode === 'plate';
    }

    const frontPreview = makePreviewGroup(frontHalf, baseMat, accentMat);
    const backPreview = makePreviewGroup(backHalf, baseMat, accentMat);

    if (effectiveMode === 'plate') {
        frontPreview.position.set(-offsetX, 0, 0);
        backPreview.position.set(offsetX, 0, 0);
        displayRoot.add(frontPreview);
        displayRoot.add(backPreview);

        if (pegsGeom) {
            const pegsPreview = new THREE.Mesh(pegsGeom.clone(), pegMat);
            pegsPreview.position.set(0, pegOffsetY, 0);
            displayRoot.add(pegsPreview);
        }
    } else {
        // Assembled 3D coin: Front on +Z, Back flipped 180° around Y on -Z
        frontPreview.position.set(0, 0, 0);
        backPreview.rotation.y = Math.PI;
        backPreview.position.set(0, 0, 0);
        displayRoot.add(frontPreview);
        displayRoot.add(backPreview);
    }

    // Build unrotated raw Z-up export groups for binary STLExporter (flat on Z = 0)
    const exportMat = new THREE.MeshBasicMaterial();

    exportMeshes.front = new THREE.Group();
    if (frontHalf.mergedExportGeometry) {
        exportMeshes.front.add(new THREE.Mesh(frontHalf.mergedExportGeometry, exportMat));
    }

    exportMeshes.back = new THREE.Group();
    if (backHalf.mergedExportGeometry) {
        exportMeshes.back.add(new THREE.Mesh(backHalf.mergedExportGeometry, exportMat));
    }

    if (pegsGeom) {
        exportMeshes.pegs = new THREE.Group();
        exportMeshes.pegs.add(new THREE.Mesh(pegsGeom, exportMat));
    }

    // Combined Build Plate (Z = 0 flat)
    exportMeshes.plate = new THREE.Group();
    if (frontHalf.mergedExportGeometry) {
        const f = new THREE.Mesh(frontHalf.mergedExportGeometry.clone(), exportMat);
        f.position.set(-offsetX, 0, 0);
        exportMeshes.plate.add(f);
    }
    if (backHalf.mergedExportGeometry) {
        const b = new THREE.Mesh(backHalf.mergedExportGeometry.clone(), exportMat);
        b.position.set(offsetX, 0, 0);
        exportMeshes.plate.add(b);
    }
    if (pegsGeom) {
        const p = new THREE.Mesh(pegsGeom.clone(), exportMat);
        p.position.set(0, pegOffsetY, 0);
        exportMeshes.plate.add(p);
    }

    // Single Combined Coin (Z-up, lifted cleanly so lowest back-face relief rests exactly on Z = 0)
    exportMeshes.combined = new THREE.Group();
    if (frontHalf.mergedExportGeometry) {
        const f = new THREE.Mesh(frontHalf.mergedExportGeometry.clone(), exportMat);
        f.position.set(0, 0, -0.01);
        exportMeshes.combined.add(f);
    }
    if (backHalf.mergedExportGeometry) {
        const b = new THREE.Mesh(backHalf.mergedExportGeometry.clone(), exportMat);
        b.rotation.y = Math.PI;
        b.position.set(0, 0, 0.01);
        exportMeshes.combined.add(b);
    }
    exportMeshes.combined.updateMatrixWorld(true);
    const combinedBounds = new THREE.Box3().setFromObject(exportMeshes.combined);
    const combinedMinZ = Number.isFinite(combinedBounds.min.z) ? combinedBounds.min.z : 0;
    if (Number.isFinite(combinedBounds.min.z)) {
        for (const child of exportMeshes.combined.children) {
            child.position.z -= combinedMinZ;
        }
    }

    // Store separated Base/Detail geometries for multi-color 3MF export (Bambu Studio / AMS)
    exportColorData = {
        baseColorHex: preset.baseColorHex || '#1d70d6',
        accentColorHex: preset.accentColorHex || '#facc15',
        offsetX,
        pegOffsetY,
        combinedShiftZ: -combinedMinZ,
        frontBase: frontHalf.baseGeometry ? frontHalf.baseGeometry.clone() : null,
        frontAccent: frontHalf.accentGeometry ? frontHalf.accentGeometry.clone() : null,
        backBase: backHalf.baseGeometry ? backHalf.baseGeometry.clone() : null,
        backAccent: backHalf.accentGeometry ? backHalf.accentGeometry.clone() : null,
        pegs: pegsGeom ? pegsGeom.clone() : null
    };

    const pegTris = pegsGeom ? Math.floor((pegsGeom.attributes.position.count ?? 0) / 3) : 0;
    const totalTriangles = frontHalf.triangleCount + backHalf.triangleCount + pegTris;
    const rebuildDurationMs = Math.round(performance.now() - startMs);

    return {
        triangleCount: totalTriangles,
        rebuildDurationMs,
        halfThicknessMm: safety.halfBaseHeightMm,
        effectiveSocketDepthMm: safety.effectiveSocketDepthMm,
        effectivePegHeightMm: safety.effectivePegHeightMm,
        hasUsablePins: safety.hasUsablePins,
        warningMessage: safety.warningMessage
    };
}

export function setCameraView(presetView) {
    if (!camera || !controls) return;

    switch (presetView) {
        case 'front':
            camera.position.set(0, 105, 0.01);
            controls.target.set(0, 0, 0);
            break;
        case 'back':
            camera.position.set(0, -105, -0.01);
            controls.target.set(0, 0, 0);
            break;
        default:
            camera.position.set(0, 88, 92);
            controls.target.set(0, 2, 0);
            break;
    }

    controls.update();
}

export function exportStl(exportTarget, fileName) {
    const targetGroup = exportMeshes[exportTarget];
    if (!targetGroup || targetGroup.children.length === 0) {
        throw new Error(`No 3D geometry available for export target '${exportTarget}'.`);
    }

    targetGroup.updateMatrixWorld(true);
    const exporter = new STLExporter();
    const binaryData = exporter.parse(targetGroup, { binary: true });

    const blob = new Blob([binaryData], { type: 'application/octet-stream' });
    triggerDownload(blob, fileName || `token-${exportTarget}.stl`);
}

function triggerDownload(blob, fileName) {
    const url = URL.createObjectURL(blob);
    try {
        const link = document.createElement('a');
        link.href = url;
        link.download = fileName;
        document.body.appendChild(link);
        link.click();
        document.body.removeChild(link);
    } finally {
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }
}

export function export3Mf(exportTarget, fileName) {
    if (!exportColorData) {
        throw new Error('No 3D geometry available for 3MF export.');
    }

    const {
        baseColorHex,
        accentColorHex,
        offsetX,
        pegOffsetY,
        combinedShiftZ,
        frontBase,
        frontAccent,
        backBase,
        backAccent,
        pegs
    } = exportColorData;

    const makeHalfParts = (prefix, baseGeom, accentGeom, transformFn = null) => {
        const parts = [];
        if (baseGeom) {
            parts.push({ name: `${prefix}_Base`, geometry: baseGeom, materialIndex: 0, transformFn });
        }
        if (accentGeom) {
            parts.push({ name: `${prefix}_Detail`, geometry: accentGeom, materialIndex: 1, transformFn });
        }
        return parts;
    };

    const assemblies = [];
    if (exportTarget === 'plate') {
        assemblies.push({
            name: 'Front_Half',
            offset: [-offsetX, 0, 0],
            parts: makeHalfParts('Front', frontBase, frontAccent)
        });
        assemblies.push({
            name: 'Back_Half',
            offset: [offsetX, 0, 0],
            parts: makeHalfParts('Back', backBase, backAccent)
        });
        if (pegs) {
            assemblies.push({
                name: 'Alignment_Pegs',
                offset: [0, pegOffsetY, 0],
                parts: [{ name: 'Alignment_Pegs', geometry: pegs, materialIndex: 0 }]
            });
        }
    } else if (exportTarget === 'front') {
        assemblies.push({
            name: 'Front_Half',
            parts: makeHalfParts('Front', frontBase, frontAccent)
        });
    } else if (exportTarget === 'back') {
        assemblies.push({
            name: 'Back_Half',
            parts: makeHalfParts('Back', backBase, backAccent)
        });
    } else if (exportTarget === 'combined') {
        const frontShift = (x, y, z) => [x, y, z - 0.01 + combinedShiftZ];
        // Flip Back Half 180° around Y: (x, y, z) -> (-x, y, -z)
        const backFlipShift = (x, y, z) => [-x, y, -z + 0.01 + combinedShiftZ];
        assemblies.push({
            name: 'Combined_Token',
            parts: [
                ...makeHalfParts('Front', frontBase, frontAccent, frontShift),
                ...makeHalfParts('Back', backBase, backAccent, backFlipShift)
            ]
        });
    } else {
        throw new Error(`Unsupported 3MF export target '${exportTarget}'.`);
    }

    const bytes = buildMultiColor3MfBytes({ baseColorHex, accentColorHex, assemblies });
    const blob = new Blob([bytes], { type: 'model/3mf' });
    triggerDownload(blob, fileName || `token-${exportTarget}.3mf`);
}

export async function normalizeRasterImage(dataUri, maxSize = 256) {
    return await normalizeRasterDataUri(dataUri, maxSize);
}

export function dispose() {
    buildGeneration++;
    if (animationFrameId !== null) {
        cancelAnimationFrame(animationFrameId);
        animationFrameId = null;
    }
    if (resizeObserver) {
        resizeObserver.disconnect();
        resizeObserver = null;
    }
    clearBuiltMeshes();
    if (controls) {
        controls.dispose();
        controls = null;
    }
    if (scene) {
        disposeObject3D(scene);
        scene = null;
    }
    if (renderer) {
        renderer.dispose();
        renderer = null;
    }
    displayRoot = null;
    buildPlateGrid = null;
    containerElement = null;
}
