import os
import glob
import time
from openai import OpenAI

# 1. Connect to your running LM Studio instance
# Ensure the Developer Server is started in LM Studio (default port 1234)
client = OpenAI(base_url="http://localhost:1234/v1", api_key="lm-studio")

# 2. Target path ("." targets the current folder where the script resides)
REPO_PATH = "." 

# 3. System instructions engineered for network architecture completion
CLEANUP_PROMPT = """You are an expert senior C# multiplayer networking developer. 
Your task is to analyze the provided file, identify where networking components, synchronization, or message handling are missing, and implement them.

CRITICAL NETWORKING IMPLEMENTATION RULES:
- Identify fields, state variables, or components that need network synchronization (e.g., entity positions, game state, component data changes).
- Implement the required network synchronization logic using best practices for high-performance C# networking.
- If using an RPC or message-passing pattern, cleanly implement the message serialization, sending, or handling logic.
- Ensure proper separation of server-authoritative logic and client-side interpolation/prediction where applicable.
- DO NOT remove, alter, or delete any existing comments, raw fields, or structure properties. 
- Maintain all original logic and non-network functional behavior exactly.

OUTPUT RULE:
- Respond ONLY with the fully completed, valid C# source code combining the original code with your new networking additions. 
- Do NOT include markdown code fencing (```csharp), headers, introductions, or conversational text.
"""

def clean_markdown_artifacts(text):
    """Safely strips out markdown wrapper fences if the model hallucinates them."""
    lines = text.splitlines()
    if lines and lines[0].strip().startswith("```"):
        lines = lines[1:]
    if lines and lines[-1].strip().startswith("```"):
        lines = lines[:-1]
    return "\n".join(lines).strip()

def process_single_file(file_path):
    print(f"🧹 Scanning: {file_path}...")
    
    # Read the original file
    with open(file_path, "r", encoding="utf-8") as f:
        original_code = f.read()
    
    if not original_code.strip():
        print(f"⏭️  Skipping empty file: {file_path}")
        return

    start_time = time.time()
    try:
        # Stream compilation parameters to LM Studio
        response = client.chat.completions.create(
            model="qwen2.5-coder-14b", # Target identifier matching LM Studio engine
            messages=[
                {"role": "system", "content": CLEANUP_PROMPT},
                {"role": "user", "content": original_code}
            ],
            temperature=0.1,  # Keeps behavior strict and logical
            top_p=0.95
        )
        
        raw_output = response.choices[0].message.content
        cleaned_code = clean_markdown_artifacts(raw_output)
        
        # Guard rail: prevent erasing a file if the response is corrupted/empty
        if not cleaned_code or len(cleaned_code) < 10:
            print(f"⚠️ Guardrail triggered: Response too short. Aborting overwrite for {file_path}")
            return

        # Overwrite the original source file with modern refactored code
        with open(file_path, "w", encoding="utf-8") as f:
            f.write(cleaned_code)
            
        elapsed = time.time() - start_time
        print(f"✅ Polished: {file_path} ({elapsed:.1f}s)")
        
    except Exception as e:
        print(f"❌ Error compiling payload for {file_path}: {e}")

def main():
    # Recursively find all C# resource assets
    search_pattern = os.path.join(REPO_PATH, "**", "*.cs")
    all_files = glob.glob(search_pattern, recursive=True)
    
    # Strictly exclude build, framework binaries, and system metadata folders
    excluded_directories = ["obj", "bin", ".vs", ".git", "packages", "Properties", "artifacts"]
    
    target_files = [
        f for f in all_files
        if not any(folder in f.split(os.sep) for folder in excluded_directories)
    ]
    
    print("=" * 60)
    print(f"🚀 Found {len(target_files)} C# files ready for bulk processing.")
    print("=" * 60)
    
    # Sequential pipeline processing loop
    for index, file_path in enumerate(target_files, 1):
        print(f"\n[File {index}/{len(target_files)}]")
        process_single_file(file_path)
        
    print("\n🏁 Pipeline Complete! All target files have been checked and updated.")

if __name__ == "__main__":
    main()
