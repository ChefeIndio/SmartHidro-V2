# -*- coding: utf-8 -*-
"""
Smart Hidro - prepara o dataset YOLO, treina o yolo11n e exporta smarthidro_pontos.onnx.

Uso (no Windows, na maquina do usuario):
    python preparar_e_treinar.py
Opcoes:
    --base "C:\\Users\\Espaco Smart\\Desktop\\imagens"   pasta com as plantas, o .zip YOLO e o .json COCO
    --epochs 100 --imgsz 1024 --batch 4
    --so-preparar                                         monta o dataset e para (sem treinar)
    --projeto-revit "C:\\...\\BahrHidro.Revit"            pasta do projeto BahrHidro.Revit (copia para Modelos\\ e para o bin\\)
"""
import argparse
import importlib
import json
import random
import shutil
import subprocess
import sys
import unicodedata
import zipfile
from pathlib import Path

BASE_PADRAO = r"C:\Users\Espaco Smart\Desktop\imagens"
EXT_IMG = {".jpg", ".jpeg", ".png", ".webp", ".bmp"}


# ------------------------------------------------------------------------------------------------ dependencias
def garantir_dependencias():
    pacotes = {"ultralytics": "ultralytics", "onnx": "onnx", "cv2": "opencv-python", "PIL": "pillow", "numpy": "numpy"}
    faltam = []
    for modulo, pip_nome in pacotes.items():
        try:
            importlib.import_module(modulo)
        except ImportError:
            faltam.append(pip_nome)
    if faltam:
        print(f"[deps] instalando: {', '.join(faltam)}")
        subprocess.check_call([sys.executable, "-m", "pip", "install", *faltam])


# ------------------------------------------------------------------------------------------------ utilidades
def ascii_simples(nome: str) -> str:
    s = unicodedata.normalize("NFKD", nome).encode("ascii", "ignore").decode("ascii")
    s = "".join(c if (c.isalnum() or c in "-_.") else "_" for c in s)
    return s.strip("_") or "img"


def decodificar_nome_zip(nome: str) -> str:
    """Alguns zips guardam acentos como '#U00e1' (escape do Info-ZIP). Desfaz isso."""
    import re
    return re.sub(r"#U([0-9a-fA-F]{4})", lambda m: chr(int(m.group(1), 16)), nome)


def chave(nome: str) -> str:
    """Chave de casamento imagem <-> anotacao: sem acento, minuscula, so letras e digitos."""
    s = unicodedata.normalize("NFKD", decodificar_nome_zip(nome)).encode("ascii", "ignore").decode("ascii").lower()
    return "".join(c for c in s if c.isalnum())


def iou_norm(a, b):
    """a, b = (cx, cy, w, h) normalizados."""
    ax0, ay0, ax1, ay1 = a[0] - a[2] / 2, a[1] - a[3] / 2, a[0] + a[2] / 2, a[1] + a[3] / 2
    bx0, by0, bx1, by1 = b[0] - b[2] / 2, b[1] - b[3] / 2, b[0] + b[2] / 2, b[1] + b[3] / 2
    iw, ih = max(0.0, min(ax1, bx1) - max(ax0, bx0)), max(0.0, min(ay1, by1) - max(ay0, by0))
    inter = iw * ih
    uni = a[2] * a[3] + b[2] * b[3] - inter
    return inter / uni if uni > 0 else 0.0


def ler_yolo_txt(caminho: Path):
    caixas = []
    if not caminho.exists():
        return caixas
    for linha in caminho.read_text(encoding="utf-8", errors="ignore").splitlines():
        p = linha.split()
        if len(p) < 5:
            continue
        try:
            caixas.append((int(float(p[0])), float(p[1]), float(p[2]), float(p[3]), float(p[4])))
        except ValueError:
            pass
    return caixas


def bbox_coco_para_yolo(ann, largura, altura):
    """Poligono (segmentation) vira bounding box; sem poligono usa o bbox [x, y, w, h]."""
    xs, ys = [], []
    for seg in ann.get("segmentation") or []:
        if isinstance(seg, list) and len(seg) >= 6:
            xs += seg[0::2]
            ys += seg[1::2]
    if xs and ys:
        x0, x1, y0, y1 = min(xs), max(xs), min(ys), max(ys)
    else:
        x, y, w, h = ann["bbox"]
        x0, y0, x1, y1 = x, y, x + w, y + h
    cx, cy = (x0 + x1) / 2 / largura, (y0 + y1) / 2 / altura
    w, h = (x1 - x0) / largura, (y1 - y0) / altura
    return (min(max(cx, 0), 1), min(max(cy, 0), 1), min(max(w, 0), 1), min(max(h, 0), 1))


def forma_via_para_yolo(f, largura, altura):
    """Forma do VIA (polygon/polyline, rect, circle, ellipse) -> (cx, cy, w, h) normalizados."""
    nome = f.get("name")
    if nome in ("polygon", "polyline") and f.get("all_points_x"):
        xs, ys = f["all_points_x"], f["all_points_y"]
        x0, x1, y0, y1 = min(xs), max(xs), min(ys), max(ys)
    elif nome == "rect":
        x0, y0, x1, y1 = f["x"], f["y"], f["x"] + f["width"], f["y"] + f["height"]
    elif nome in ("circle", "ellipse"):
        rx, ry = f.get("rx", f.get("r", 0)), f.get("ry", f.get("r", 0))
        x0, x1, y0, y1 = f["cx"] - rx, f["cx"] + rx, f["cy"] - ry, f["cy"] + ry
    else:
        return None
    x0, x1, y0, y1 = max(x0, 0), min(x1, largura), max(y0, 0), min(y1, altura)
    if x1 - x0 < 1 or y1 - y0 < 1:
        return None
    return ((x0 + x1) / 2 / largura, (y0 + y1) / 2 / altura, (x1 - x0) / largura, (y1 - y0) / altura)


# ------------------------------------------------------------------------------------------------ etapa 1: unificar anotacoes
def unificar(base: Path):
    from PIL import Image

    trabalho = base / "_trabalho"
    if trabalho.exists():
        shutil.rmtree(trabalho)
    (trabalho / "imagens").mkdir(parents=True)
    (trabalho / "labels").mkdir()

    # 1) extrai o .zip YOLO
    extraido = base / "_labels_yolo"
    if extraido.exists():
        shutil.rmtree(extraido)
    extraido.mkdir(parents=True)
    zips = sorted(base.glob("labels_*.zip"))
    for z in zips:
        with zipfile.ZipFile(z) as zf:
            for info in zf.infolist():
                if info.is_dir():
                    continue
                alvo = extraido / Path(decodificar_nome_zip(info.filename)).name
                alvo.write_bytes(zf.read(info))
    txt_yolo = {}  # chave(stem) -> caminho
    for t in extraido.rglob("*.txt"):
        if t.stem.lower() in ("classes", "labels", "obj.names"):
            continue
        txt_yolo[chave(t.stem)] = t
    print(f"[labels] {len(zips)} zip(s), {len(txt_yolo)} arquivo(s) .txt de anotacao")

    # 2) JSON: COCO (images/categories/annotations) ou VIA/VGG (um objeto por imagem com "regions" de poligonos)
    coco_anns, nomes_classes, via_anns = {}, {}, {}
    jsons = sorted(base.glob("labels_*.json"))
    for j in jsons:
        d = json.loads(j.read_text(encoding="utf-8"))
        if isinstance(d, dict) and "annotations" in d and "categories" in d:
            cats = sorted(d.get("categories", []), key=lambda c: c["id"])
            for i, c in enumerate(cats):          # mesmo mapeamento do MakeSense: indice YOLO = posicao na lista de categorias
                nomes_classes.setdefault(i, c["name"])
            mapa_cat = {c["id"]: i for i, c in enumerate(cats)}
            mapa_img = {im["id"]: im for im in d.get("images", [])}
            for a in d.get("annotations", []):
                im = mapa_img.get(a["image_id"])
                if im is None or a["category_id"] not in mapa_cat:
                    continue
                coco_anns.setdefault(chave(Path(im["file_name"]).stem), []).append((mapa_cat[a["category_id"]], a, im))
        elif isinstance(d, dict) and d and all(isinstance(v, dict) and "regions" in v for v in d.values()):
            rotulos = {}                           # ordem de 1a aparicao = ordem dos rotulos no MakeSense = id YOLO
            for arq, v in d.items():
                regs = v["regions"].values() if isinstance(v["regions"], dict) else v["regions"]
                for r in regs:
                    rot = (r.get("region_attributes") or {}).get("label")
                    if rot is None:
                        continue
                    rotulos.setdefault(rot, len(rotulos))
                    via_anns.setdefault(chave(Path(v.get("filename", arq)).stem), []).append((rot, r["shape_attributes"]))
            for rot, i in rotulos.items():
                nomes_classes.setdefault(i, rot)
        else:
            print(f"[aviso] formato de JSON nao reconhecido em {j.name}; ignorado")
    via_id = {n: i for i, n in nomes_classes.items()}
    print(f"[labels] classes (id -> nome): {nomes_classes}")

    # nomes de classe vindos de um labels.txt dentro do zip (se existir e o COCO nao trouxe)
    if not nomes_classes:
        for t in extraido.rglob("*.txt"):
            if t.stem.lower() in ("classes", "labels"):
                for i, linha in enumerate(t.read_text(encoding="utf-8", errors="ignore").splitlines()):
                    if linha.strip():
                        nomes_classes[i] = linha.strip()
                break

    # 3) imagens: webp -> jpg, nomes ASCII
    itens = []  # (nome_novo_sem_ext, caminho_jpg, caixas)
    usados = set()
    for img in sorted(p for p in base.iterdir() if p.is_file() and p.suffix.lower() in EXT_IMG):
        novo = ascii_simples(img.stem)
        base_nome, k = novo, 1
        while novo in usados:
            k += 1
            novo = f"{base_nome}_{k}"
        usados.add(novo)
        destino = trabalho / "imagens" / f"{novo}.jpg"
        with Image.open(img) as im:
            im = im.convert("RGB")
            largura, altura = im.size
            im.save(destino, "JPEG", quality=95)
        k = chave(img.stem)
        caixas = [(c, cx, cy, w, h) for c, cx, cy, w, h in ler_yolo_txt(txt_yolo[k])] if k in txt_yolo else []
        extras = 0
        for rot, forma in via_anns.get(k, []):
            nova = forma_via_para_yolo(forma, largura, altura)
            cls = via_id.get(rot)
            if nova is None or cls is None:
                continue
            if not any(c == cls and iou_norm((cx, cy, w, h), nova) > 0.5 for c, cx, cy, w, h in caixas):
                caixas.append((cls, *nova))
                extras += 1
        for cls, ann, im_info in coco_anns.get(k, []):
            lw, lh = im_info.get("width", largura), im_info.get("height", altura)
            nova = bbox_coco_para_yolo(ann, lw, lh)
            if not any(c == cls and iou_norm((cx, cy, w, h), nova) > 0.5 for c, cx, cy, w, h in caixas):
                caixas.append((cls, *nova))
                extras += 1
        print(f"[img] {img.name} -> {destino.name}: {len(caixas)} caixa(s) ({extras} vinda(s) do JSON)")
        itens.append((novo, destino, caixas))
        for c, *_ in caixas:
            nomes_classes.setdefault(c, f"classe_{c}")
    if not nomes_classes:
        raise SystemExit("Nenhuma classe encontrada (COCO sem categorias e sem labels.txt).")
    return itens, dict(sorted(nomes_classes.items()))


# ------------------------------------------------------------------------------------------------ aumento de dados
def transformar(caixas, modo):
    """Ajusta as coordenadas YOLO (cx, cy, w, h normalizados) para cada transformacao da imagem."""
    novas = []
    for c, cx, cy, w, h in caixas:
        if modo == "orig":
            n = (cx, cy, w, h)
        elif modo == "rot90":       # sentido horario
            n = (1 - cy, cx, h, w)
        elif modo == "rot180":
            n = (1 - cx, 1 - cy, w, h)
        elif modo == "rot270":      # 90 graus anti-horario
            n = (cy, 1 - cx, h, w)
        elif modo == "flipH":
            n = (1 - cx, cy, w, h)
        elif modo == "flipV":
            n = (cx, 1 - cy, w, h)
        else:
            raise ValueError(modo)
        novas.append((c, *n))
    return novas


def transformar_imagem(img, modo):
    import cv2
    return {
        "orig": lambda i: i,
        "rot90": lambda i: cv2.rotate(i, cv2.ROTATE_90_CLOCKWISE),
        "rot180": lambda i: cv2.rotate(i, cv2.ROTATE_180),
        "rot270": lambda i: cv2.rotate(i, cv2.ROTATE_90_COUNTERCLOCKWISE),
        "flipH": lambda i: cv2.flip(i, 1),
        "flipV": lambda i: cv2.flip(i, 0),
    }[modo](img)


MODOS = ["orig", "rot90", "rot180", "rot270", "flipH", "flipV"]


def escrever_label(caminho: Path, caixas):
    caminho.write_text("".join(f"{c} {cx:.6f} {cy:.6f} {w:.6f} {h:.6f}\n" for c, cx, cy, w, h in caixas), encoding="utf-8")


def montar_dataset(base: Path, itens, nomes):
    import cv2

    ds = base / "dataset_smarthidro"
    if ds.exists():
        shutil.rmtree(ds)
    for sub in ("images/train", "images/val", "labels/train", "labels/val"):
        (ds / sub).mkdir(parents=True)

    rnd = random.Random(42)
    com_caixas = [i for i in itens if i[2]]
    ordem = com_caixas[:]
    rnd.shuffle(ordem)
    n_val = max(1, round(len(ordem) * 0.2)) if len(ordem) > 1 else 0
    val = ordem[:n_val]
    treino = [i for i in itens if i not in val]
    if not treino:            # so uma imagem anotada: usa a mesma para treino e validacao
        treino, val = itens, itens
    print(f"[dataset] treino: {len(treino)} imagem(ns) x {len(MODOS)} variacoes; validacao: {len(val)} imagem(ns)")

    for nome, jpg, caixas in val:
        shutil.copy2(jpg, ds / "images/val" / f"{nome}.jpg")
        escrever_label(ds / "labels/val" / f"{nome}.txt", caixas)
    for nome, jpg, caixas in treino:
        img = cv2.imdecode(__import__("numpy").fromfile(str(jpg), dtype="uint8"), cv2.IMREAD_COLOR)
        for modo in MODOS:
            saida = transformar_imagem(img, modo)
            alvo = ds / "images/train" / f"{nome}_{modo}.jpg"
            ok, buf = cv2.imencode(".jpg", saida, [cv2.IMWRITE_JPEG_QUALITY, 95])
            buf.tofile(str(alvo))
            escrever_label(ds / "labels/train" / f"{nome}_{modo}.txt", transformar(caixas, modo))

    nomes_yaml = "\n".join(f"  {i}: {n}" for i, n in nomes.items())
    (ds / "data.yaml").write_text(
        f"path: {ds.as_posix()}\ntrain: images/train\nval: images/val\nnc: {len(nomes)}\nnames:\n{nomes_yaml}\n", encoding="utf-8")
    (ds / "classes.json").write_text(json.dumps({str(i): n for i, n in nomes.items()}, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"[dataset] {ds}")
    return ds


# ------------------------------------------------------------------------------------------------ treino + exportacao
def treinar_e_exportar(base: Path, ds: Path, epochs, imgsz, batch, projeto_revit):
    from ultralytics import YOLO

    modelo = YOLO("yolo11n.pt")
    modelo.train(data=str(ds / "data.yaml"), imgsz=imgsz, epochs=epochs, batch=batch,
                 project=str(base / "runs"), name="smarthidro", exist_ok=True, workers=2, patience=0)
    best = base / "runs" / "smarthidro" / "weights" / "best.pt"
    if not best.exists():
        raise SystemExit(f"best.pt nao encontrado em {best}")
    onnx_gerado = YOLO(str(best)).export(format="onnx", imgsz=imgsz)
    destino = base / "smarthidro_pontos.onnx"
    shutil.copy2(onnx_gerado, destino)
    shutil.copy2(ds / "classes.json", base / "classes.json")
    print(f"[onnx] {destino}")
    copiar_para_plugin(destino, ds / "classes.json", projeto_revit)


def copiar_para_plugin(onnx: Path, classes: Path, projeto_revit):
    """Copia para BahrHidro.Revit\\Modelos (o .csproj copia para a saida no build) e, se existir, para o bin\\ ja compilado."""
    raiz = Path(projeto_revit) if projeto_revit else None
    if raiz is None:
        for pasta in (Path.home() / "Desktop", Path.home() / "Documents", Path.home() / "Downloads", Path.home() / "source"):
            if pasta.exists():
                achados = list(pasta.glob("**/BahrHidro.Revit/BahrHidro.Revit.csproj"))[:1]
                if achados:
                    raiz = achados[0].parent
                    break
    if raiz is None or not raiz.exists():
        print("[plugin] projeto BahrHidro.Revit nao encontrado: copie smarthidro_pontos.onnx e classes.json para BahrHidro.Revit\\Modelos manualmente (ou use --projeto-revit).")
        return
    destinos = [raiz / "Modelos"] + [p / "Modelos" for p in raiz.glob("bin/*/net8.0-windows")]
    for d in destinos:
        d.mkdir(parents=True, exist_ok=True)
        shutil.copy2(onnx, d / "smarthidro_pontos.onnx")
        shutil.copy2(classes, d / "classes.json")
        print(f"[plugin] copiado para {d}")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", default=BASE_PADRAO)
    ap.add_argument("--epochs", type=int, default=100)
    ap.add_argument("--imgsz", type=int, default=1024)
    ap.add_argument("--batch", type=int, default=4)
    ap.add_argument("--so-preparar", action="store_true")
    ap.add_argument("--projeto-revit", default=None)
    a = ap.parse_args()

    base = Path(a.base)
    if not base.exists():
        raise SystemExit(f"Pasta nao encontrada: {base}")
    garantir_dependencias()
    itens, nomes = unificar(base)
    ds = montar_dataset(base, itens, nomes)
    if a.so_preparar:
        return
    treinar_e_exportar(base, ds, a.epochs, a.imgsz, a.batch, a.projeto_revit)


if __name__ == "__main__":
    main()
