use inkstone_io::{brush_import::read_brush_files, ProjectLibrary};
use plist::{Dictionary, Uid, Value};
use rusqlite::Connection;
use std::{
    fs::{self, File},
    io::Write,
    path::{Path, PathBuf},
};
use tempfile::tempdir;
use zip::{write::SimpleFileOptions, ZipWriter};

fn dict(entries: &[(&str, Value)]) -> Value {
    Value::Dictionary(
        entries
            .iter()
            .map(|(k, v)| ((*k).to_owned(), v.clone()))
            .collect::<Dictionary>(),
    )
}

fn archive() -> Vec<u8> {
    let uid = |id| Value::Uid(Uid::new(id));
    let main = dict(&[
        ("$class", uid(3)),
        ("name", uid(2)),
        ("plotSpacing", 0.4.into()),
        ("paintSize", 0.25.into()),
        ("maxSize", 1.0.into()),
        ("paintOpacity", 0.7.into()),
        ("dynamicsPressureSize", 0.8.into()),
        ("shapeAngle", std::f64::consts::FRAC_PI_2.into()),
    ]);
    let root = dict(&[
        ("$archiver", "NSKeyedArchiver".into()),
        ("$top", dict(&[("root", uid(1))])),
        (
            "$objects",
            Value::Array(vec![
                "$null".into(),
                main,
                "圆笔".into(),
                dict(&[("$classname", "SilicaBrush".into())]),
            ]),
        ),
    ]);
    let mut bytes = Vec::new();
    root.to_writer_binary(&mut bytes).unwrap();
    bytes
}

fn zip(path: &Path, entries: &[(&str, &[u8])]) {
    let mut w = ZipWriter::new(File::create(path).unwrap());
    for (name, data) in entries {
        w.start_file(*name, SimpleFileOptions::default()).unwrap();
        w.write_all(data).unwrap();
    }
    w.finish().unwrap();
}

fn computed_abr(path: &Path) {
    let mut bytes = vec![0, 2, 0, 1, 0, 1, 0, 0, 0, 14, 0, 0, 0, 0];
    for word in [27i16, 45, 60, -35, 70] {
        bytes.extend(word.to_be_bytes());
    }
    fs::write(path, bytes).unwrap();
}

#[test]
fn legacy_computed_abr_preserves_geometry() {
    let dir = tempdir().unwrap();
    let path = dir.path().join("Tools.abr");
    computed_abr(&path);
    let batch = read_brush_files(&[path]).unwrap();
    assert_eq!(batch.report.imported, 1);
    let p = &batch.presets[0];
    assert_eq!(p.folder, "Tools");
    assert_eq!(p.recipe.size, 45.0);
    assert_eq!(p.recipe.profile.roundness, 0.60);
    assert_eq!(p.recipe.profile.hardness, 0.70);
    assert_eq!(p.recipe.profile.angle, -35.0);
    assert_eq!(p.recipe.profile.spacing, 0.27);
}

#[test]
fn keyed_brush_and_manifest_use_settings_and_ignore_reset() {
    let dir = tempdir().unwrap();
    let one = dir.path().join("One.brush");
    let set = dir.path().join("Some.brushset");
    let data = archive();
    zip(&one, &[("Brush.archive", &data)]);
    let manifest = dict(&[
        ("name", "水墨".into()),
        ("brushes", Value::Array(vec!["a".into(), "b".into()])),
    ]);
    let mut xml = Vec::new();
    manifest.to_writer_xml(&mut xml).unwrap();
    zip(
        &set,
        &[
            ("brushset.plist", &xml),
            ("a/Brush.archive", &data),
            ("a/Reset/Brush.archive", &data),
            ("b/Brush.archive", b"unknown"),
        ],
    );
    let batch = read_brush_files(&[one, set]).unwrap();
    assert_eq!(
        (
            batch.report.imported,
            batch.report.failed_files,
            batch.report.skipped_presets
        ),
        (2, 0, 1)
    );
    assert_eq!(batch.presets[1].folder, "水墨");
    for p in &batch.presets {
        assert_eq!(p.title, "圆笔");
        assert_eq!(p.recipe.size, 128.0);
        assert_eq!(p.recipe.opacity, 0.7);
        assert_eq!(p.recipe.profile.spacing, 0.4);
        assert!(p.recipe.profile.pressure_size_enabled);
        assert!((p.recipe.profile.angle - 90.0).abs() < 0.01);
    }
}

#[test]
fn sut_uses_active_variant_and_batch_survives_reopen() {
    let dir = tempdir().unwrap();
    let path = dir.path().join("csp.sut");
    let db = Connection::open(&path).unwrap();
    db.execute_batch("CREATE TABLE Node(NodeName,NodeOutputOp,NodeVariantID,NodeInitVariantID);
        CREATE TABLE Variant(VariantID,BrushSize,BrushThickness,Opacity,BrushFlow,BrushSizeEffector);
        INSERT INTO Node VALUES('Real pen',10,7,8);
        INSERT INTO Variant VALUES(7,42,25,32,78,NULL),(8,15,100,100,100,NULL);").unwrap();
    let mut effector = vec![0; 44];
    effector[3] = 44;
    effector[11] = 0x10;
    effector[15] = 20;
    db.execute(
        "UPDATE Variant SET BrushSizeEffector=?1 WHERE VariantID=7",
        [effector],
    )
    .unwrap();
    drop(db);
    let abr = dir.path().join("Set.abr");
    computed_abr(&abr);
    let batch = read_brush_files(&[path, abr]).unwrap();
    let pen = &batch.presets[0];
    assert_eq!(pen.title, "Real pen");
    assert_eq!(pen.recipe.size, 42.0);
    assert_eq!(pen.recipe.profile.roundness, 0.25);
    assert_eq!(pen.recipe.opacity, 0.32);
    assert!(pen.recipe.profile.pressure_size_enabled);
    assert_eq!(pen.recipe.profile.size_pressure_min, 0.2);
    let lib = ProjectLibrary::open(Some(dir.path())).unwrap();
    lib.append_custom_presets(&batch.presets).unwrap();
    drop(lib);
    let reopened = ProjectLibrary::open(Some(dir.path())).unwrap();
    assert_eq!(reopened.custom_presets().unwrap(), batch.presets);
    let catalog = dir.path().join("custom_brushes.json");
    fs::write(&catalog, b"broken catalog").unwrap();
    assert!(reopened.append_custom_presets(&batch.presets).is_err());
    assert_eq!(fs::read(catalog).unwrap(), b"broken catalog");
}

#[test]
fn unrelated_and_oversized_inputs_fail_without_placeholder_brushes() {
    let dir = tempdir().unwrap();
    let bad = dir.path().join("Bad.abr");
    fs::write(&bad, [0, 42, 0, 1, 0, 0]).unwrap();
    let large = dir.path().join("Large.abr");
    File::create(&large)
        .unwrap()
        .set_len((256 << 20) + 1)
        .unwrap();
    let db = dir.path().join("Unrelated.sut");
    Connection::open(&db)
        .unwrap()
        .execute("CREATE TABLE Items(id)", [])
        .unwrap();
    let zip_file = dir.path().join("Unrelated.brush");
    zip(&zip_file, &[("Brush.archive", b"bplist00")]);
    let mixed = read_brush_files(&[bad, large, db, zip_file]).unwrap();
    assert_eq!(mixed.report.failed_files, 4);
    assert!(mixed.presets.is_empty());
    assert!(read_brush_files(&vec![PathBuf::new(); 257]).is_err());
}
